using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Fix All that applies one fix at a time, so each fix sees the
/// code produced by the previous ones. A batch fixer computes every edit from the original
/// document, which lets two fixes declare the same variable name.
/// </summary>
internal static class SequentialFixAll
{
    /// <summary>
    /// The scopes of the Fix All providers: the default ones plus the containing member and
    /// type.
    /// </summary>
    public static ImmutableArray<FixAllScope> Scopes { get; } =
    [
        FixAllScope.Document,
        FixAllScope.Project,
        FixAllScope.Solution,
        FixAllScope.ContainingMember,
        FixAllScope.ContainingType,
    ];

    /// <summary>
    /// Applies the fix selected by <paramref name="equivalenceKey"/> to one access, or returns
    /// null when it no longer applies.
    /// </summary>
    public delegate Document? ApplyFix<in TNode>(
        Document document,
        SyntaxNode root,
        SemanticModel model,
        TNode target,
        string? equivalenceKey,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Creates the provider for diagnostics reported on the <paramref name="memberName"/> name
    /// of a member access.
    /// </summary>
    public static FixAllProvider Create(
        string memberName,
        ApplyFix<MemberAccessExpressionSyntax> apply
    ) =>
        Create(
            (root, diagnostic) =>
                FixerSyntax.FindMemberAccess(root, diagnostic.Location.SourceSpan, memberName),
            apply
        );

    /// <summary>
    /// Creates the provider for diagnostics whose target node is located by
    /// <paramref name="find"/>.
    /// </summary>
    public static FixAllProvider Create<TNode>(
        Func<SyntaxNode, Diagnostic, TNode?> find,
        ApplyFix<TNode> apply
    )
        where TNode : SyntaxNode =>
        FixAllProvider.Create(
            async (context, document, diagnostics) =>
                await FixDocumentAsync(context, document, diagnostics, find, apply)
                    .ConfigureAwait(false),
            Scopes
        );

    /// <summary>
    /// Restricts <paramref name="provider"/> to the action identified by
    /// <paramref name="equivalenceKey"/>. Roslyn asks for one provider per code fix, not per
    /// action, so for any other key this one returns no Fix All action.
    /// </summary>
    public static FixAllProvider OnlyFor(FixAllProvider provider, string equivalenceKey) =>
        new SingleActionFixAllProvider(provider, equivalenceKey);

    private static async Task<Document> FixDocumentAsync<TNode>(
        FixAllContext context,
        Document document,
        ImmutableArray<Diagnostic> diagnostics,
        Func<SyntaxNode, Diagnostic, TNode?> find,
        ApplyFix<TNode> apply
    )
        where TNode : SyntaxNode
    {
        CancellationToken cancellationToken = context.CancellationToken;
        SyntaxNode? root = await document
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);
        if (root == null)
        {
            return document;
        }

        // Annotate every target up front: positions shift as soon as the first fix is applied.
        Dictionary<SyntaxNode, SyntaxAnnotation> targets = [];
        List<SyntaxAnnotation> order = [];
        foreach (Diagnostic diagnostic in diagnostics.OrderBy(d => d.Location.SourceSpan.Start))
        {
            TNode? target = find(root, diagnostic);
            if (target != null && !targets.ContainsKey(target))
            {
                SyntaxAnnotation annotation = new();
                targets.Add(target, annotation);
                order.Add(annotation);
            }
        }

        Document current = document.WithSyntaxRoot(
            root.ReplaceNodes(targets.Keys, (original, rewritten) =>
                rewritten.WithAdditionalAnnotations(targets[original])
            )
        );

        foreach (SyntaxAnnotation annotation in order)
        {
            SyntaxNode? currentRoot = await current
                .GetSyntaxRootAsync(cancellationToken)
                .ConfigureAwait(false);
            SemanticModel? model = await current
                .GetSemanticModelAsync(cancellationToken)
                .ConfigureAwait(false);

            // An earlier fix may have replaced the target already.
            TNode? target = currentRoot
                ?.GetAnnotatedNodes(annotation)
                .OfType<TNode>()
                .FirstOrDefault();
            if (currentRoot == null || model == null || target == null)
            {
                continue;
            }

            current = apply(
                current,
                currentRoot,
                model,
                target,
                context.CodeActionEquivalenceKey,
                cancellationToken
            ) ?? current;
        }

        return current;
    }

    private sealed class SingleActionFixAllProvider(FixAllProvider inner, string equivalenceKey)
        : FixAllProvider
    {
        public override IEnumerable<FixAllScope> GetSupportedFixAllScopes() =>
            inner.GetSupportedFixAllScopes();

        public override IEnumerable<string> GetSupportedFixAllDiagnosticIds(
            CodeFixProvider originalCodeFixProvider
        ) => inner.GetSupportedFixAllDiagnosticIds(originalCodeFixProvider);

        public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext) =>
            fixAllContext.CodeActionEquivalenceKey == equivalenceKey
                ? inner.GetFixAsync(fixAllContext)
                : Task.FromResult<CodeAction?>(null);
    }
}
