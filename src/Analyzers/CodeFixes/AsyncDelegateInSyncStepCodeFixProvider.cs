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

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC016 - switches to the <c>…Async</c> pipeline step and awaits it, or only
/// renames it when a non-async function returns the Task. The fix is withheld when neither is
/// possible or the rewrite would not compile.
/// </summary>
[ExportCodeFixProvider(
    LanguageNames.CSharp,
    Name = nameof(AsyncDelegateInSyncStepCodeFixProvider)
)]
[Shared]
public class AsyncDelegateInSyncStepCodeFixProvider : CodeFixProvider
{
    /// <summary>Equivalence key of the rename action.</summary>
    public const string UseAsyncKey = "LARC016.UseAsync";

    /// <inheritdoc />
    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [AsyncDelegateInSyncStepAnalyzer.DiagnosticId];

    /// <summary>No Fix All: each site changes control flow and types.</summary>
    public sealed override FixAllProvider? GetFixAllProvider() => null;

    /// <inheritdoc />
    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (
            root?.FindToken(context.Diagnostics[0].Location.SourceSpan.Start).Parent
                is not SimpleNameSyntax name
            || name.FirstAncestorOrSelf<InvocationExpressionSyntax>() is not { } invocation
        )
        {
            return;
        }

        SemanticModel model = (
            await context
                .Document.GetSemanticModelAsync(context.CancellationToken)
                .ConfigureAwait(false)
        )!;

        if (
            model.GetEnclosingSymbol(invocation.SpanStart, context.CancellationToken)
            is not IMethodSymbol function
        )
        {
            return;
        }

        string newName = name.Identifier.ValueText + "Async";
        InvocationExpressionSyntax renamed = invocation.ReplaceToken(
            name.Identifier,
            SyntaxFactory.Identifier(newName).WithTriviaFrom(name.Identifier)
        );

        SyntaxAnnotation marker = new();
        SyntaxNode replacement;

        if (function.IsAsync)
        {
            // 'await' cannot be written in the middle of a '?.' chain.
            if (IsInConditionalAccess(invocation))
            {
                return;
            }

            replacement = Await(invocation, renamed.WithAdditionalAnnotations(marker));
        }
        else if (
            ResultPipelineMethods.IsAwaitable(function.ReturnType)
            && invocation.Parent is ReturnStatementSyntax
                or ArrowExpressionClauseSyntax
                or LambdaExpressionSyntax
        )
        {
            replacement = renamed.WithAdditionalAnnotations(marker);
        }
        else
        {
            return;
        }

        Document changed = context.Document.WithSyntaxRoot(
            root.ReplaceNode(invocation, replacement)
        );

        if (
            !await IsValidAsync(
                    context.Document,
                    changed,
                    marker,
                    newName,
                    context.CancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: "Use " + newName,
                createChangedDocument: _ => Task.FromResult(changed),
                equivalenceKey: UseAsyncKey
            ),
            context.Diagnostics[0]
        );
    }

    private static bool IsInConditionalAccess(InvocationExpressionSyntax invocation) =>
        invocation
            .Ancestors()
            .TakeWhile(node => !ResultReturnContext.IsFunctionBoundary(node))
            .OfType<ConditionalAccessExpressionSyntax>()
            .Any(access => access.WhenNotNull.Span.Contains(invocation.Span));

    /// <summary>
    /// Awaits <paramref name="renamed"/> in place of <paramref name="invocation"/>, in
    /// parentheses when a member or element of the value is read.
    /// </summary>
    private static ExpressionSyntax Await(
        InvocationExpressionSyntax invocation,
        InvocationExpressionSyntax renamed
    )
    {
        ExpressionSyntax awaited = SyntaxFactory.AwaitExpression(
            SyntaxFactory.Token(
                default,
                SyntaxKind.AwaitKeyword,
                SyntaxFactory.TriviaList(SyntaxFactory.Space)
            ),
            renamed.WithoutTrivia()
        );

        SyntaxNode value = invocation;
        while (value.Parent.IsKind(SyntaxKind.SuppressNullableWarningExpression))
        {
            value = value.Parent!;
        }

        bool isReceiver = value.Parent switch
        {
            MemberAccessExpressionSyntax member => member.Expression == value,
            ElementAccessExpressionSyntax element => element.Expression == value,
            ConditionalAccessExpressionSyntax conditional => conditional.Expression == value,
            _ => false,
        };

        return (isReceiver ? FixerSyntax.ParenthesizeIfNeeded(awaited) : awaited).WithTriviaFrom(
            invocation
        );
    }

    /// <summary>
    /// No new errors may appear, the rewritten statement or member must be free of errors, and
    /// the call must bind to the pipeline <paramref name="newName"/>.
    /// </summary>
    private static async Task<bool> IsValidAsync(
        Document original,
        Document changed,
        SyntaxAnnotation marker,
        string newName,
        CancellationToken cancellationToken
    )
    {
        if (
            !await RewriteValidation
                .AddsNoErrorsAsync(original, changed, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            return false;
        }

        SemanticModel model = (
            await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false)
        )!;
        InvocationExpressionSyntax rewritten = (
            await changed.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false)
        )!
            .GetAnnotatedNodes(marker)
            .OfType<InvocationExpressionSyntax>()
            .Single();

        // The original may not have compiled at this very spot, so an equal error count is not
        // enough: the rewrite could have traded one error for another.
        SyntaxNode site =
            rewritten.FirstAncestorOrSelf<SyntaxNode>(node =>
                node is StatementSyntax or MemberDeclarationSyntax
            ) ?? rewritten;

        return model
                .GetDiagnostics(site.Span, cancellationToken)
                .All(d => d.Severity != DiagnosticSeverity.Error)
            && model.GetSymbolInfo(rewritten, cancellationToken).Symbol is IMethodSymbol bound
            && ResultPipelineMethods.IsPipelineMethod(bound, newName);
    }
}
