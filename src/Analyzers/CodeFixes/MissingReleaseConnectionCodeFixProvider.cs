using System.Collections.Generic;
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
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC044 - moves the statements that follow the acquisition into a
/// <c>try</c> whose <c>finally</c> calls <c>ReleaseConnection(...)</c>, or appends that call
/// to the <c>finally</c> of the <c>try</c> that already is the only following statement.
/// Withheld when releasing at the end of the block could change behavior or stop compiling.
/// </summary>
[ExportCodeFixProvider(
    LanguageNames.CSharp,
    Name = nameof(MissingReleaseConnectionCodeFixProvider)
)]
[Shared]
public class MissingReleaseConnectionCodeFixProvider : CodeFixProvider
{
    private const string _title = "Release the connection in a finally block";
    private const string _equivalenceKey = "LARC044.TryFinally";

    /// <inheritdoc />
    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [MissingReleaseConnectionAnalyzer.DiagnosticId];

    /// <summary>Nested wraps overlap, so they cannot be batched.</summary>
    /// <returns><c>null</c>.</returns>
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

        if (
            root == null
            || model == null
            || root.FindNode(
                context.Diagnostics[0].Location.SourceSpan,
                getInnermostNodeForTie: true
            )
                is not InvocationExpressionSyntax invocation
            || !IsCalledOnThisInstance(invocation)
            || !MissingReleaseConnectionAnalyzer.TryGetAcquiredLocal(
                invocation,
                model,
                out ILocalSymbol local
            )
            || FindDeclaration(invocation, local, model) is not { } declaration
            || declaration.Parent is not BlockSyntax block
        )
        {
            return;
        }

        List<StatementSyntax> following = block
            .Statements.Skip(block.Statements.IndexOf(declaration) + 1)
            .ToList();

        if (following.Count == 0 || !CanRelease(block, declaration, following, local, model))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _title,
                createChangedDocument: c =>
                    ReleaseInFinallyAsync(context.Document, declaration, local.Name, c),
                equivalenceKey: _equivalenceKey
            ),
            context.Diagnostics[0]
        );
    }

    // Another instance's connection must not be released through 'this'.
    private static bool IsCalledOnThisInstance(InvocationExpressionSyntax invocation) =>
        invocation.Expression
            is SimpleNameSyntax
                or MemberAccessExpressionSyntax
                {
                    Expression: ThisExpressionSyntax or BaseExpressionSyntax
                };

    private static LocalDeclarationStatementSyntax? FindDeclaration(
        InvocationExpressionSyntax invocation,
        ILocalSymbol local,
        SemanticModel model
    ) =>
        invocation.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>()
            is { Declaration.Variables.Count: 1 } statement
        && statement.UsingKeyword.IsKind(SyntaxKind.None)
        && statement.Declaration.Variables[0] is { Initializer: { } initializer } declarator
        && initializer.Span.Contains(invocation.Span)
        && SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(declarator), local)
            ? statement
            : null;

    private static bool CanRelease(
        BlockSyntax block,
        LocalDeclarationStatementSyntax declaration,
        List<StatementSyntax> following,
        ILocalSymbol local,
        SemanticModel model
    ) =>
        // Directives could end up unbalanced across the new braces.
        !block
            .DescendantTrivia()
            .Any(t => t.IsDirective && t.SpanStart >= declaration.Span.End)
        && BindsToRepositoryRelease(following[0].SpanStart, local.Name, model)
        && !HasEntryFromOutside(block, following, model)
        && !CallsRelease(following, local, model)
        && !(
            following is [TryStatementSyntax { Finally: { } existing }]
            && model.AnalyzeControlFlow(existing.Block)
                is not { Succeeded: true, EndPointIsReachable: true }
        )
        && !ConnectionMayOutliveBlock(following, local, model);

    // Also rejects a local whose type cannot be passed to ReleaseConnection.
    private static bool BindsToRepositoryRelease(
        int position,
        string name,
        SemanticModel model
    ) =>
        model
            .GetSpeculativeSymbolInfo(
                position,
                ParseExpression($"ReleaseConnection({name})"),
                SpeculativeBindingOption.BindAsExpression
            )
            .Symbol
            is IMethodSymbol
            {
                Name: "ReleaseConnection",
                ContainingType.Name: "RepositoryBase"
            };

    // Local functions and labels moved into the try block are hidden from code outside it.
    private static bool HasEntryFromOutside(
        BlockSyntax block,
        List<StatementSyntax> following,
        SemanticModel model
    )
    {
        ISymbol[] hidden =
        [
            .. following
                .Where(s => s is LocalFunctionStatementSyntax or LabeledStatementSyntax)
                .Cast<SyntaxNode>()
                .Select(node => model.GetDeclaredSymbol(node))
                .OfType<ISymbol>(),
        ];

        return hidden.Length > 0
            && block
                .Statements.TakeWhile(s => s != following[0])
                .SelectMany(s => s.DescendantNodes())
                .OfType<IdentifierNameSyntax>()
                .Any(id =>
                    hidden.Contains(
                        model.GetSymbolInfo(id).Symbol,
                        SymbolEqualityComparer.Default
                    )
                );
    }

    // A release that is already there would run a second time from the finally.
    private static bool CallsRelease(
        List<StatementSyntax> following,
        ILocalSymbol local,
        SemanticModel model
    ) =>
        following
            .SelectMany(s => s.DescendantNodes())
            .OfType<InvocationExpressionSyntax>()
            .Any(call =>
                model.GetSymbolInfo(call).Symbol is { Name: "ReleaseConnection" }
                && call.ArgumentList.Arguments.Any(a => References(a, [local], model))
            );

    /// <summary>
    /// Determines whether the connection, or something created from it, is captured, returned,
    /// stored outside the block or left running, so releasing it here could break its user.
    /// </summary>
    private static bool ConnectionMayOutliveBlock(
        List<StatementSyntax> following,
        ILocalSymbol local,
        SemanticModel model
    )
    {
        // The connection and the locals that may hold on to it.
        HashSet<ISymbol> tracked = new(SymbolEqualityComparer.Default) { local };
        SyntaxNode[] nodes = [.. following.SelectMany(s => s.DescendantNodesAndSelf())];

        int count;
        do
        {
            count = tracked.Count;

            foreach (SyntaxNode node in nodes)
            {
                switch (node)
                {
                    case AnonymousFunctionExpressionSyntax
                        or LocalFunctionStatementSyntax
                        or QueryExpressionSyntax when References(node, tracked, model):
                        return true;

                    case ReturnStatementSyntax { Expression: { } returned }
                        when Carries(returned, tracked, model):
                        return true;

                    case YieldStatementSyntax { Expression: { } yielded }
                        when Carries(yielded, tracked, model):
                        return true;

                    case VariableDeclaratorSyntax { Initializer.Value: { } value } declarator
                        when Carries(value, tracked, model)
                            && model.GetDeclaredSymbol(declarator) is { } declared:
                        tracked.Add(declared);
                        break;

                    case AssignmentExpressionSyntax assignment
                        when Carries(assignment.Right, tracked, model):
                        if (
                            model.GetSymbolInfo(assignment.Left).Symbol is not ILocalSymbol target
                            || !IsDeclaredIn(target, following, local)
                        )
                        {
                            return true;
                        }

                        tracked.Add(target);
                        break;

                    // A task that is not awaited may still be using the connection.
                    case ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call }
                        when IsTask(model.GetTypeInfo(call).Type)
                            && References(call, tracked, model):
                        return true;
                }
            }
        } while (tracked.Count != count);

        return false;
    }

    private static bool IsDeclaredIn(
        ILocalSymbol target,
        List<StatementSyntax> following,
        ILocalSymbol connection
    ) =>
        SymbolEqualityComparer.Default.Equals(target, connection)
        || target.DeclaringSyntaxReferences.Any(r =>
            following.Any(s => s.Span.Contains(r.Span))
        );

    private static bool References(
        SyntaxNode node,
        ICollection<ISymbol> tracked,
        SemanticModel model
    ) =>
        node.DescendantNodesAndSelf(n => !WrapSafety.IsNameof(n))
            .OfType<IdentifierNameSyntax>()
            .Any(id =>
                model.GetSymbolInfo(id).Symbol is { } symbol && tracked.Contains(symbol)
            );

    // True when the value of 'expression' may still need the connection after the block ends.
    private static bool Carries(
        ExpressionSyntax expression,
        ICollection<ISymbol> tracked,
        SemanticModel model
    ) =>
        References(expression, tracked, model)
        && (
            Holds(expression, tracked, model)
            || TypeCarries(model.GetTypeInfo(expression).Type, depth: 0)
        );

    // True when the value is a tracked local itself, or a new object given one directly.
    private static bool Holds(
        SyntaxNode node,
        ICollection<ISymbol> tracked,
        SemanticModel model
    ) =>
        node switch
        {
            IdentifierNameSyntax => model.GetSymbolInfo(node).Symbol is { } symbol
                && tracked.Contains(symbol),
            ParenthesizedExpressionSyntax
            or CastExpressionSyntax
            or PostfixUnaryExpressionSyntax
            or ConditionalExpressionSyntax
            or BinaryExpressionSyntax
            or BaseObjectCreationExpressionSyntax
            or AnonymousObjectCreationExpressionSyntax
            or ArrayCreationExpressionSyntax
            or ImplicitArrayCreationExpressionSyntax
            or TupleExpressionSyntax
            or ArgumentListSyntax
            or ArgumentSyntax
            or InitializerExpressionSyntax
            or AnonymousObjectMemberDeclaratorSyntax
            or AssignmentExpressionSyntax => node
                .ChildNodes()
                .Any(child => Holds(child, tracked, model)),
            // C# 12 collection expressions and their elements.
            _ when node.Kind().ToString() is "CollectionExpression" or "ExpressionElement" => node
                .ChildNodes()
                .Any(child => Holds(child, tracked, model)),
            _ => false,
        };

    private static bool TypeCarries(ITypeSymbol? type, int depth)
    {
        if (type == null || depth > 3)
        {
            return true;
        }

        if (
            type.TypeKind == TypeKind.Enum
            || type.SpecialType
                is >= SpecialType.System_Boolean
                    and <= SpecialType.System_String
                    or SpecialType.System_DateTime
        )
        {
            return false;
        }

        if (
            type.SpecialType == SpecialType.System_Object
            || type.TypeKind
                is TypeKind.Interface
                    or TypeKind.Delegate
                    or TypeKind.Dynamic
                    or TypeKind.TypeParameter
                    or TypeKind.Error
            || IsTask(type)
            || type.AllInterfaces.Any(i => i.Name is "IDisposable" or "IAsyncDisposable")
        )
        {
            return true;
        }

        return type switch
        {
            IArrayTypeSymbol array => TypeCarries(array.ElementType, depth + 1),
            INamedTypeSymbol named => named.TypeArguments.Any(a => TypeCarries(a, depth + 1)),
            _ => true,
        };
    }

    private static bool IsTask(ITypeSymbol? type) =>
        type is { Name: "Task" or "ValueTask" }
        && type.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";

    private static async Task<Document> ReleaseInFinallyAsync(
        Document document,
        LocalDeclarationStatementSyntax declaration,
        string name,
        CancellationToken cancellationToken
    )
    {
        SyntaxNode? root = await document
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);

        if (root == null || declaration.Parent is not BlockSyntax block)
        {
            return document;
        }

        SyntaxTrivia endOfLine = FixerSyntax.DocumentEndOfLine(root);
        int index = block.Statements.IndexOf(declaration);
        List<StatementSyntax> following = block.Statements.Skip(index + 1).ToList();
        StatementSyntax release = ExpressionStatement(
                InvocationExpression(
                    IdentifierName("ReleaseConnection"),
                    ArgumentList(
                        SingletonSeparatedList(
                            Argument(IdentifierName(declaration.Declaration.Variables[0].Identifier))
                        )
                    )
                )
            )
            .WithTrailingTrivia(endOfLine);

        TryStatementSyntax result =
            following is [TryStatementSyntax { Finally: { } existing } only]
                ? only.WithFinally(
                    existing.WithBlock(Append(existing.Block, release, endOfLine))
                )
                : Wrap(following, release, endOfLine);

        // Formatted here: the code action's own formatting pass would use the default
        // newline rather than the document's.
        SyntaxAnnotation format = new();
        IEnumerable<StatementSyntax> statements = block
            .Statements.Take(index + 1)
            .Append(result.WithAdditionalAnnotations(format));
        Workspace workspace = document.Project.Solution.Workspace;

        return document.WithSyntaxRoot(
            Formatter.Format(
                root.ReplaceNode(block, block.WithStatements(List(statements))),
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

    private static BlockSyntax Append(
        BlockSyntax block,
        StatementSyntax statement,
        SyntaxTrivia endOfLine
    )
    {
        // '{ Log(); }' on one line needs a break before the new statement.
        SyntaxToken previous = block.CloseBraceToken.GetPreviousToken();
        if (!previous.TrailingTrivia.Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia)))
        {
            statement = statement.WithLeadingTrivia(endOfLine);
        }

        return block.AddStatements(statement);
    }

    private static TryStatementSyntax Wrap(
        List<StatementSyntax> statements,
        StatementSyntax release,
        SyntaxTrivia endOfLine
    )
    {
        // Blank lines before the first statement stay outside the try block.
        SyntaxTriviaList leading = statements[0].GetLeadingTrivia();
        int blank = 0;
        for (int i = 0; i < leading.Count; i++)
        {
            if (leading[i].IsKind(SyntaxKind.EndOfLineTrivia))
            {
                blank = i + 1;
            }
            else if (!leading[i].IsKind(SyntaxKind.WhitespaceTrivia))
            {
                break;
            }
        }

        statements[0] = statements[0].WithLeadingTrivia(leading.Skip(blank));

        int last = statements.Count - 1;
        if (!statements[last].GetTrailingTrivia().Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia)))
        {
            statements[last] = statements[last]
                .WithTrailingTrivia(statements[last].GetTrailingTrivia().Add(endOfLine));
        }

        SyntaxToken open = Token(SyntaxKind.OpenBraceToken).WithTrailingTrivia(endOfLine);
        SyntaxToken close = Token(SyntaxKind.CloseBraceToken).WithTrailingTrivia(endOfLine);

        return TryStatement(
            Token(SyntaxKind.TryKeyword)
                .WithLeadingTrivia(leading.Take(blank))
                .WithTrailingTrivia(endOfLine),
            Block(open, List(statements), close),
            catches: default,
            FinallyClause(
                Token(SyntaxKind.FinallyKeyword).WithTrailingTrivia(endOfLine),
                Block(open, SingletonList(release), close)
            )
        );
    }
}