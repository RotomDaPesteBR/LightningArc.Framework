using System;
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
    /// <c>using</c>. When the last sits in a conditional (<c>#if</c>) region it goes before the
    /// first one that is not a <c>global using</c>, and at the top of the file, below its
    /// header, when there is none.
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

        if (root.Usings.Count > 0 && ConditionalDepth(root, root.Usings.Last()) == 0)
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

        // `global using` directives must precede all others.
        int index = root.Usings.TakeWhile(u => u.GlobalKeyword.RawKind != 0).Count();

        if (index > 0)
        {
            // Close the region the preceding directive is in before adding the new one.
            UsingDirectiveSyntax previous = root.Usings[index - 1];
            SyntaxToken next = previous.GetLastToken().GetNextToken(includeZeroWidth: true);
            int length = RegionEnd(next.LeadingTrivia, ConditionalDepth(root, previous));
            directive = directive.WithLeadingTrivia(next.LeadingTrivia.Take(length));
            root = root.ReplaceToken(
                next,
                next.WithLeadingTrivia(next.LeadingTrivia.Skip(length))
            );
        }
        else if (root.Externs.Count == 0)
        {
            // Externs must stay first; without them the file header belongs to the first token.
            SyntaxToken first = root.GetFirstToken(includeZeroWidth: true);
            int length = HeaderLength(first.LeadingTrivia);
            directive = directive.WithLeadingTrivia(first.LeadingTrivia.Take(length));
            root = root.ReplaceToken(
                first,
                first.WithLeadingTrivia(first.LeadingTrivia.Skip(length))
            );
        }

        return root.WithUsings(root.Usings.Insert(index, directive));
    }

    // The number of `#if` regions open where the directive starts.
    private static int ConditionalDepth(
        CompilationUnitSyntax root,
        UsingDirectiveSyntax directive
    )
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

        return depth;
    }

    // The number of leading trivia up to the `#endif` that closes the outermost of `depth`
    // open regions; 0 when nothing is open or the regions do not close here.
    private static int RegionEnd(SyntaxTriviaList trivia, int depth)
    {
        for (int i = 0; depth > 0 && i < trivia.Count; i++)
        {
            if (trivia[i].IsKind(SyntaxKind.IfDirectiveTrivia))
            {
                depth++;
            }
            else if (trivia[i].IsKind(SyntaxKind.EndIfDirectiveTrivia) && --depth == 0)
            {
                return i + 1;
            }
        }

        return 0;
    }

    // `#define` and `#undef` are errors after the first token, so nothing may be inserted above
    // one, nor inside the region that holds it. Inactive code counts: another build
    // configuration may compile it.
    private static int SymbolDirectivesLength(SyntaxTriviaList trivia)
    {
        int length = 0;
        int depth = 0;
        bool closing = false;

        for (int i = 0; i < trivia.Count; i++)
        {
            switch (trivia[i].Kind())
            {
                case SyntaxKind.IfDirectiveTrivia:
                case SyntaxKind.RegionDirectiveTrivia:
                    depth++;
                    break;

                case SyntaxKind.EndIfDirectiveTrivia:
                case SyntaxKind.EndRegionDirectiveTrivia:
                    depth--;

                    if (closing && depth == 0)
                    {
                        length = i + 1;
                        closing = false;
                    }

                    break;

                case SyntaxKind.DefineDirectiveTrivia:
                case SyntaxKind.UndefDirectiveTrivia:
                case SyntaxKind.DisabledTextTrivia when DefinesSymbols(trivia[i]):
                    length = i + 1;
                    closing = depth > 0;
                    break;
            }
        }

        // The blank lines that follow belong to the header too.
        while (
            length > 0
            && length < trivia.Count
            && trivia[length].IsKind(SyntaxKind.EndOfLineTrivia)
        )
        {
            length++;
        }

        return length;
    }

    private static bool DefinesSymbols(SyntaxTrivia disabledText) =>
        disabledText
            .ToString()
            .Split('\n')
            .Select(line => line.TrimStart())
            .Any(line => line.StartsWith("#define ") || line.StartsWith("#undef "));

    // How much of the file's leading trivia has to stay above a directive inserted at the top:
    // everything up to the last blank line, plus directives that configure the whole file. Doc
    // comments, regions, conditional blocks and comments attached to the code stay with it,
    // unless a `#define` or `#undef` further down forces them up.
    private static int HeaderLength(SyntaxTriviaList trivia) =>
        Math.Max(FileHeaderLength(trivia), SymbolDirectivesLength(trivia));

    private static int FileHeaderLength(SyntaxTriviaList trivia)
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
