using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC017 - returns the discarded error.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ErrorDiscardedCodeFixProvider))]
[Shared]
public class ErrorDiscardedCodeFixProvider : CodeFixProvider
{
    /// <summary>Equivalence key of the return action.</summary>
    public const string ReturnKey = "LARC017.Return";

    private const string _returnTitle = "Return the error";

    /// <inheritdoc />
    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [ErrorDiscardedAnalyzer.DiagnosticId];

    // No Fix-All: every site is a control-flow decision.
    /// <inheritdoc />
    public sealed override FixAllProvider? GetFixAllProvider() => null;

    /// <inheritdoc />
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

        ExpressionStatementSyntax? statement = root.FindNode(
                context.Diagnostics[0].Location.SourceSpan,
                getInnermostNodeForTie: true
            )
            .AncestorsAndSelf()
            .OfType<ExpressionStatementSyntax>()
            .FirstOrDefault();

        if (statement?.Parent is not BlockSyntax)
        {
            return;
        }

        ResultTypeRecognizer recognizer = ResultTypeRecognizer.Resolve(model.Compilation);
        if (
            !ResultReturnContext.CanInsertReturn(
                statement,
                afterStatement: false,
                model,
                recognizer
            ) || WouldReturnSuccess(statement, model, recognizer)
        )
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _returnTitle,
                createChangedDocument: _ =>
                    Task.FromResult(
                        context.Document.WithSyntaxRoot(
                            root.ReplaceNode(statement, ToReturn(statement))
                        )
                    ),
                equivalenceKey: ReturnKey
            ),
            context.Diagnostics[0]
        );
    }

    /// <summary>
    /// Determines whether returning the error would build a successful result holding it: the
    /// function returns <c>Result&lt;T&gt;</c> with an <c>Error</c> type <c>T</c> that the
    /// expression converts to, so the conversion from the value wins over the one from
    /// <c>Error</c>.
    /// </summary>
    private static bool WouldReturnSuccess(
        StatementSyntax statement,
        SemanticModel model,
        ResultTypeRecognizer recognizer
    )
    {
        SyntaxNode function = statement
            .Ancestors()
            .First(ResultReturnContext.IsFunctionBoundary);
        IMethodSymbol? method = (
            function is AnonymousFunctionExpressionSyntax
                ? model.GetSymbolInfo(function).Symbol
                : model.GetDeclaredSymbol(function)
        ) as IMethodSymbol;
        ITypeSymbol? type = model.GetTypeInfo(((ExpressionStatementSyntax)statement).Expression).Type;

        return type != null
            && ResultTypeRecognizer.UnwrapTask(method?.ReturnType)
                is INamedTypeSymbol { TypeArguments: { Length: 1 } arguments }
            && recognizer.IsErrorType(arguments[0])
            && model.Compilation.ClassifyCommonConversion(type, arguments[0]).IsImplicit;
    }

    private static ReturnStatementSyntax ToReturn(ExpressionStatementSyntax statement) =>
        ReturnStatement(
                Token(
                    statement.GetLeadingTrivia(),
                    SyntaxKind.ReturnKeyword,
                    TriviaList(Space)
                ),
                statement.Expression.WithoutLeadingTrivia(),
                statement.SemicolonToken
            );
}
