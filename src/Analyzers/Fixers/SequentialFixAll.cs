using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Fix All for member-access diagnostics that applies one fix at a time, so each fix sees the
/// code produced by the previous ones. A batch fixer computes every edit from the original
/// document, which lets two fixes declare the same variable name.
/// </summary>
internal static class SequentialFixAll
{
    /// <summary>
    /// Applies the fix selected by <paramref name="equivalenceKey"/> to one access, or returns
    /// null when it no longer applies.
    /// </summary>
    public delegate Document? ApplyFix(
        Document document,
        SyntaxNode root,
        SemanticModel model,
        MemberAccessExpressionSyntax access,
        string? equivalenceKey,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Creates the provider for diagnostics reported on the <paramref name="memberName"/> name
    /// of a member access.
    /// </summary>
    public static FixAllProvider Create(string memberName, ApplyFix apply) =>
        FixAllProvider.Create(
            async (context, document, diagnostics) =>
                await FixDocumentAsync(context, document, diagnostics, memberName, apply)
                    .ConfigureAwait(false)
        );

    private static async Task<Document> FixDocumentAsync(
        FixAllContext context,
        Document document,
        ImmutableArray<Diagnostic> diagnostics,
        string memberName,
        ApplyFix apply
    )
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
            MemberAccessExpressionSyntax? access = FixerSyntax.FindMemberAccess(
                root,
                diagnostic.Location.SourceSpan,
                memberName
            );
            if (access != null && !targets.ContainsKey(access))
            {
                SyntaxAnnotation annotation = new();
                targets.Add(access, annotation);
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

            // An earlier fix may have replaced the access already.
            MemberAccessExpressionSyntax? access = currentRoot
                ?.GetAnnotatedNodes(annotation)
                .OfType<MemberAccessExpressionSyntax>()
                .FirstOrDefault();
            if (currentRoot == null || model == null || access == null)
            {
                continue;
            }

            current = apply(
                current,
                currentRoot,
                model,
                access,
                context.CodeActionEquivalenceKey,
                cancellationToken
            ) ?? current;
        }

        return current;
    }
}
