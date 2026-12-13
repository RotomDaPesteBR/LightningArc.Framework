using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Small syntax helpers shared by the code fix providers.
/// </summary>
internal static class FixerSyntax
{
    /// <summary>
    /// Finds the member access whose name, equal to <paramref name="memberName"/>, is at
    /// <paramref name="nameSpan"/>.
    /// </summary>
    public static MemberAccessExpressionSyntax? FindMemberAccess(
        SyntaxNode root,
        TextSpan nameSpan,
        string memberName
    ) =>
        root.FindToken(nameSpan.Start)
            .Parent?.AncestorsAndSelf()
            .OfType<MemberAccessExpressionSyntax>()
            .FirstOrDefault(access =>
                access.Name.Span.Start == nameSpan.Start
                && access.Name.Identifier.ValueText == memberName
            );

    /// <summary>
    /// Finds the node of type <typeparamref name="TNode"/> spanning the first additional
    /// location of <paramref name="diagnostic"/>, where analyzers that mark only part of a node
    /// put the whole of it. Returns null when the diagnostic has no such node.
    /// </summary>
    public static TNode? FindAdditionalNode<TNode>(SyntaxNode root, Diagnostic diagnostic)
        where TNode : SyntaxNode
    {
        if (diagnostic.AdditionalLocations.Count == 0)
        {
            return null;
        }

        Location location = diagnostic.AdditionalLocations[0];
        TextSpan span = location.SourceSpan;
        // A location from another snapshot of the document: FindNode would throw, or find an
        // unrelated node.
        if (
            (location.SourceTree is { } tree && tree != root.SyntaxTree)
            || !root.FullSpan.Contains(span)
        )
        {
            return null;
        }

        return root.FindNode(span, getInnermostNodeForTie: true)
            .AncestorsAndSelf()
            .OfType<TNode>()
            .FirstOrDefault(node => node.Span == span);
    }

    /// <summary>
    /// Replaces with <paramref name="name"/> the reads in <paramref name="statement"/> of the
    /// same member on the same receiver symbol as <paramref name="access"/>. Reads inside
    /// lambdas, local functions, queries and <c>nameof</c> are left alone.
    /// </summary>
    public static StatementSyntax ReplaceReceiverReads(
        StatementSyntax statement,
        MemberAccessExpressionSyntax access,
        string name,
        SemanticModel model
    )
    {
        ISymbol? receiver = model.GetSymbolInfo(access.Expression).Symbol;

        IEnumerable<MemberAccessExpressionSyntax> reads = statement
            .DescendantNodes(node =>
                !ResultReturnContext.IsFunctionBoundary(node)
                && node is not QueryExpressionSyntax
                && !WrapSafety.IsNameof(node)
            )
            .OfType<MemberAccessExpressionSyntax>()
            .Where(read =>
                read.Name.Identifier.ValueText == access.Name.Identifier.ValueText
                && read.Expression.IsEquivalentTo(access.Expression)
                && SymbolEqualityComparer.Default.Equals(
                    model.GetSymbolInfo(read.Expression).Symbol,
                    receiver
                )
            );

        return statement.ReplaceNodes(reads, (read, _) =>
            IdentifierName(name).WithTriviaFrom(read)
        );
    }

    /// <summary>
    /// Returns <paramref name="baseName"/>, or the first of <c>baseName2</c>, <c>baseName3</c>…
    /// that is neither visible at <paramref name="position"/> nor declared anywhere in the
    /// enclosing member.
    /// </summary>
    public static string UniqueLocalName(SemanticModel model, int position, string baseName)
    {
        HashSet<string> taken = new(model.LookupSymbols(position).Select(s => s.Name));

        SyntaxNode root = model.SyntaxTree.GetRoot();
        SyntaxNode member = root.FindToken(position)
            .Parent?.AncestorsAndSelf()
            .OfType<MemberDeclarationSyntax>()
            .FirstOrDefault(m => m is not GlobalStatementSyntax)
            ?? root;

        foreach (SyntaxNode node in member.DescendantNodes())
        {
            string? name = node switch
            {
                VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
                SingleVariableDesignationSyntax designation => designation.Identifier.ValueText,
                ParameterSyntax parameter => parameter.Identifier.ValueText,
                ForEachStatementSyntax forEach => forEach.Identifier.ValueText,
                CatchDeclarationSyntax catchDeclaration => catchDeclaration.Identifier.ValueText,
                LocalFunctionStatementSyntax function => function.Identifier.ValueText,
                FromClauseSyntax from => from.Identifier.ValueText,
                LetClauseSyntax let => let.Identifier.ValueText,
                JoinClauseSyntax join => join.Identifier.ValueText,
                JoinIntoClauseSyntax joinInto => joinInto.Identifier.ValueText,
                QueryContinuationSyntax continuation => continuation.Identifier.ValueText,
                _ => null,
            };

            if (name != null)
            {
                taken.Add(name);
            }
        }

        string candidate = baseName;
        for (int suffix = 2; taken.Contains(candidate); suffix++)
        {
            candidate = baseName + suffix;
        }

        return candidate;
    }

    /// <summary>
    /// Wraps <paramref name="e"/> in parentheses unless it is already a primary expression.
    /// </summary>
    public static ExpressionSyntax ParenthesizeIfNeeded(ExpressionSyntax e) =>
        e switch
        {
            IdentifierNameSyntax
            or GenericNameSyntax
            or InvocationExpressionSyntax
            or ElementAccessExpressionSyntax
            or LiteralExpressionSyntax
            or ParenthesizedExpressionSyntax
            or ObjectCreationExpressionSyntax
            or ImplicitObjectCreationExpressionSyntax
            or ThisExpressionSyntax
            or BaseExpressionSyntax
            or TypeOfExpressionSyntax
            or DefaultExpressionSyntax
            or PredefinedTypeSyntax => e,
            MemberAccessExpressionSyntax member
                when member.IsKind(SyntaxKind.SimpleMemberAccessExpression) => e,
            _ => ParenthesizedExpression(e.WithoutTrivia()).WithTriviaFrom(e),
        };

    /// <summary>
    /// Returns the newline used by the document, taken from its first end-of-line trivia.
    /// </summary>
    public static SyntaxTrivia DocumentEndOfLine(SyntaxNode root)
    {
        string text = root.DescendantTrivia()
            .FirstOrDefault(t => t.IsKind(SyntaxKind.EndOfLineTrivia))
            .ToFullString();

        return text == "\r\n" ? CarriageReturnLineFeed : LineFeed;
    }
}
