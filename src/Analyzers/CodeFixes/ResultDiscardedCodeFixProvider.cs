using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC003 - stores a discarded Result and returns its error early, or inserts an
/// explicit discard ('_ = ').
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ResultDiscardedCodeFixProvider))]
[Shared]
public class ResultDiscardedCodeFixProvider : CodeFixProvider
{
    /// <summary>Equivalence key of the failure propagation action.</summary>
    public const string PropagateKey = "LARC003.Propagate";

    private const string _propagateTitle = "Propagate failure";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [ResultDiscardedAnalyzer.DiagnosticId];

    // Not BatchFixer: two propagations in one block would declare the same local.
    public sealed override FixAllProvider GetFixAllProvider() =>
        SequentialFixAll.Create<ExpressionStatementSyntax>(
            (root, diagnostic) => FindStatement(root, diagnostic.Location.SourceSpan),
            (document, root, model, statement, key, cancellationToken) =>
                key != PropagateKey ? Discard(document, root, statement)
                : CanPropagate(statement, model)
                    ? Propagate(document, root, model, statement, cancellationToken)
                : null
        );

    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        SemanticModel? model = await context
            .Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (root == null || model == null)
        {
            return;
        }

        ExpressionStatementSyntax? statement = FindStatement(
            root,
            context.Diagnostics[0].Location.SourceSpan
        );

        if (statement == null)
        {
            return;
        }

        if (CanPropagate(statement, model))
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    title: _propagateTitle,
                    createChangedDocument: c =>
                        Task.FromResult(
                            Propagate(context.Document, root, model, statement, c)
                        ),
                    equivalenceKey: PropagateKey
                ),
                context.Diagnostics[0]
            );
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: DiscardExpressionFixer.Title,
                createChangedDocument: c =>
                    DiscardExpressionFixer.ApplyAsync(context.Document, statement, c),
                equivalenceKey: nameof(ResultDiscardedCodeFixProvider)
            ),
            context.Diagnostics[0]
        );
    }

    private static ExpressionStatementSyntax? FindStatement(SyntaxNode root, TextSpan span) =>
        root.FindNode(span, getInnermostNodeForTie: true)
            .AncestorsAndSelf()
            .OfType<ExpressionStatementSyntax>()
            .FirstOrDefault();

    private static Document Discard(
        Document document,
        SyntaxNode root,
        ExpressionStatementSyntax statement
    ) =>
        document.WithSyntaxRoot(
            root.ReplaceNode(statement, DiscardExpressionFixer.Rewrite(statement))
        );

    /// <summary>
    /// Determines whether an early return can follow <paramref name="statement"/>.
    /// </summary>
    private static bool CanPropagate(ExpressionStatementSyntax statement, SemanticModel model)
    {
        if (
            statement.Parent is not BlockSyntax
            // A null Result was ignored by the original code; the guard would dereference it.
            || model.GetTypeInfo(statement.Expression).Type?.NullableAnnotation
                == NullableAnnotation.Annotated
            || !ResultReturnContext.CanReturnError(
                statement,
                model,
                ResultTypeRecognizer.Resolve(model.Compilation)
            )
        )
        {
            return false;
        }

        SyntaxNode function = statement.Ancestors().First(ResultReturnContext.IsFunctionBoundary);

        // 'return' cannot leave a 'finally' block.
        if (statement.Ancestors().TakeWhile(n => n != function).Any(n => n is FinallyClauseSyntax))
        {
            return false;
        }

        IMethodSymbol? method = (
            function is AnonymousFunctionExpressionSyntax
                ? model.GetSymbolInfo(function).Symbol
                : model.GetDeclaredSymbol(function)
        ) as IMethodSymbol;

        if (method == null || method.ReturnsByRef || method.ReturnsByRefReadonly)
        {
            return false;
        }

        // Every 'out' parameter must already be assigned where the new 'return' goes.
        DataFlowAnalysis? flow = model.AnalyzeDataFlow(statement);
        return flow is { Succeeded: true }
            && method
                .Parameters.Where(p => p.RefKind == RefKind.Out)
                .All(p =>
                    flow.DefinitelyAssignedOnEntry.Contains(p, SymbolEqualityComparer.Default)
                    || flow.AlwaysAssigned.Contains(p, SymbolEqualityComparer.Default)
                );
    }

    private static Document Propagate(
        Document document,
        SyntaxNode root,
        SemanticModel model,
        ExpressionStatementSyntax statement,
        CancellationToken cancellationToken
    )
    {
        string name = FixerSyntax.UniqueLocalName(model, statement.SpanStart, "result");
        SyntaxTrivia endOfLine = FixerSyntax.DocumentEndOfLine(root);

        SyntaxTriviaList trailing = statement.GetTrailingTrivia();
        if (!trailing.Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia)))
        {
            trailing = trailing.Add(endOfLine);
        }

        LocalDeclarationStatementSyntax declaration = LocalDeclarationStatement(
                VariableDeclaration(
                    IdentifierName("var"),
                    SingletonSeparatedList(
                        VariableDeclarator(Identifier(name))
                            .WithInitializer(
                                EqualsValueClause(statement.Expression.WithoutLeadingTrivia())
                            )
                    )
                )
            )
            .WithSemicolonToken(statement.SemicolonToken)
            .WithLeadingTrivia(statement.GetLeadingTrivia())
            .WithTrailingTrivia(trailing);

        IfStatementSyntax guard = IfStatement(
                MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    IdentifierName(name),
                    IdentifierName("IsFailure")
                ),
                ReturnStatement(
                    MemberAccessExpression(
                        SyntaxKind.SimpleMemberAccessExpression,
                        IdentifierName(name),
                        IdentifierName("Error")
                    )
                )
            )
            .WithTrailingTrivia(endOfLine);

        // Formatted here: the code action's own formatting pass would use the default
        // newline rather than the document's.
        SyntaxAnnotation format = new();
        Workspace workspace = document.Project.Solution.Workspace;

        return document.WithSyntaxRoot(
            Formatter.Format(
                root.ReplaceNode(
                    statement,
                    new SyntaxNode[]
                    {
                        declaration.WithAdditionalAnnotations(format),
                        guard.WithAdditionalAnnotations(format),
                    }
                ),
                format,
                workspace,
                workspace.Options.WithChangedOption(
                    FormattingOptions.NewLine,
                    LanguageNames.CSharp,
                    endOfLine.ToString()
                ),
                cancellationToken
            )
        );
    }
}
