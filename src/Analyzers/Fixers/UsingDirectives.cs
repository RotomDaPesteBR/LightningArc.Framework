using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Edits the <c>using</c> directives of a document on behalf of the code fix providers.
/// </summary>
internal static class UsingDirectives
{
    /// <summary>
    /// Adds <c>using <paramref name="namespaceName"/>;</c> after the last compilation-unit
    /// <c>using</c>, or at the top of the file when there is none.
    /// </summary>
    /// <param name="root">The compilation unit to edit.</param>
    /// <param name="namespaceName">The namespace to import.</param>
    /// <param name="endOfLine">The newline of the document.</param>
    /// <returns>
    /// The edited compilation unit, or <paramref name="root"/> itself when a compilation-unit
    /// or namespace-scoped <c>using</c> of that namespace already exists. Deciding whether the
    /// import is needed at a given position is up to the caller.
    /// </returns>
    public static CompilationUnitSyntax AddIfMissing(
        CompilationUnitSyntax root,
        string namespaceName,
        SyntaxTrivia endOfLine
    )
    {
        bool exists = root.DescendantNodes(node =>
                node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax
            )
            .OfType<UsingDirectiveSyntax>()
            .Any(u =>
                u.Alias == null
                && u.StaticKeyword.RawKind == 0
                && u.Name?.ToString() == namespaceName
            );

        if (exists)
        {
            return root;
        }

        UsingDirectiveSyntax directive = UsingDirective(ParseName(namespaceName))
            .NormalizeWhitespace()
            .WithTrailingTrivia(endOfLine);

        if (root.Usings.Count > 0)
        {
            UsingDirectiveSyntax last = root.Usings.Last();

            // The last `using` may end the file without a newline of its own.
            if (!last.GetTrailingTrivia().Any(t => t.ToFullString().EndsWith("\n")))
            {
                root = root.ReplaceNode(
                    last,
                    last.WithTrailingTrivia(last.GetTrailingTrivia().Add(endOfLine))
                );
            }

            return root.WithUsings(root.Usings.Add(directive));
        }

        // A file header belongs to the first token; keep it above the new directive.
        if (root.Externs.Count == 0)
        {
            SyntaxToken first = root.GetFirstToken(includeZeroWidth: true);
            directive = directive.WithLeadingTrivia(first.LeadingTrivia);
            root = root.ReplaceToken(first, first.WithLeadingTrivia());
        }

        return root.WithUsings(SingletonList(directive));
    }
}
