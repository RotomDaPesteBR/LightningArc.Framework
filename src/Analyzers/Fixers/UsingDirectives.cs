using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Edits the <c>using</c> directives of a document on behalf of the code fix providers.
/// </summary>
internal static class UsingDirectives
{
    /// <summary>
    /// Whether a compilation-unit or namespace-scoped <c>using</c> of
    /// <paramref name="namespaceName"/> exists anywhere in the file. Aliases and
    /// <c>using static</c> directives do not count.
    /// </summary>
    /// <param name="root">The compilation unit to search.</param>
    /// <param name="namespaceName">The imported namespace.</param>
    public static bool Exists(CompilationUnitSyntax root, string namespaceName) =>
        root.DescendantNodes(node =>
                node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax
            )
            .OfType<UsingDirectiveSyntax>()
            .Any(u =>
                u.Alias == null
                && u.StaticKeyword.RawKind == 0
                && u.Name?.ToString() == namespaceName
            );

    /// <summary>
    /// Adds <c>using <paramref name="namespaceName"/>;</c> after the last compilation-unit
    /// <c>using</c>. It goes before the first one when the last sits in a conditional
    /// (<c>#if</c>) region, and at the top of the file, below its header, when there is none.
    /// </summary>
    /// <param name="root">The compilation unit to edit.</param>
    /// <param name="namespaceName">The namespace to import.</param>
    /// <param name="endOfLine">The newline of the document.</param>
    /// <returns>
    /// The edited compilation unit, or <paramref name="root"/> itself when the namespace is
    /// already imported (see <see cref="Exists"/>). Deciding whether the import is needed at a
    /// given position is up to the caller.
    /// </returns>
    public static CompilationUnitSyntax AddIfMissing(
        CompilationUnitSyntax root,
        string namespaceName,
        SyntaxTrivia endOfLine
    )
    {
        if (Exists(root, namespaceName))
        {
            return root;
        }

        UsingDirectiveSyntax directive = UsingDirective(ParseName(namespaceName))
            .NormalizeWhitespace()
            .WithTrailingTrivia(endOfLine);

        if (root.Usings.Count > 0 && !IsConditional(root, root.Usings.Last()))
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

        if (root.Usings.Count == 0)
        {
            // Set the new directive apart from the code that follows.
            directive = directive.WithTrailingTrivia(endOfLine, endOfLine);
        }

        // Externs must stay first; without them the file header belongs to the first token.
        if (root.Externs.Count == 0)
        {
            SyntaxToken first = root.GetFirstToken(includeZeroWidth: true);
            int length = HeaderLength(first.LeadingTrivia);
            directive = directive.WithLeadingTrivia(first.LeadingTrivia.Take(length));
            root = root.ReplaceToken(
                first,
                first.WithLeadingTrivia(first.LeadingTrivia.Skip(length))
            );
        }

        return root.WithUsings(root.Usings.Insert(0, directive));
    }

    private static bool IsConditional(CompilationUnitSyntax root, UsingDirectiveSyntax directive)
    {
        int depth = 0;

        foreach (SyntaxTrivia trivia in root.DescendantTrivia())
        {
            if (trivia.SpanStart >= directive.SpanStart)
            {
                break;
            }

            if (trivia.IsKind(SyntaxKind.IfDirectiveTrivia))
            {
                depth++;
            }
            else if (trivia.IsKind(SyntaxKind.EndIfDirectiveTrivia))
            {
                depth--;
            }
        }

        return depth > 0;
    }

    // How much of the file's leading trivia has to stay above a directive inserted at the top:
    // everything up to the last blank line, plus directives that configure the whole file. Doc
    // comments, regions, conditional blocks and comments attached to the code stay with it.
    private static int HeaderLength(SyntaxTriviaList trivia)
    {
        int length = 0;
        bool lineHasContent = false;

        for (int i = 0; i < trivia.Count; i++)
        {
            switch (trivia[i].Kind())
            {
                case SyntaxKind.SingleLineDocumentationCommentTrivia:
                case SyntaxKind.MultiLineDocumentationCommentTrivia:
                case SyntaxKind.IfDirectiveTrivia:
                case SyntaxKind.RegionDirectiveTrivia:
                    return length;

                case SyntaxKind.DefineDirectiveTrivia:
                case SyntaxKind.UndefDirectiveTrivia:
                case SyntaxKind.NullableDirectiveTrivia:
                case SyntaxKind.PragmaWarningDirectiveTrivia:
                case SyntaxKind.PragmaChecksumDirectiveTrivia:
                    length = i + 1;
                    lineHasContent = false;
                    break;

                case SyntaxKind.EndOfLineTrivia:
                    if (!lineHasContent)
                    {
                        length = i + 1;
                    }

                    lineHasContent = false;
                    break;

                case SyntaxKind.SingleLineCommentTrivia:
                case SyntaxKind.MultiLineCommentTrivia:
                    lineHasContent = true;
                    break;
            }
        }

        return length;
    }
}
