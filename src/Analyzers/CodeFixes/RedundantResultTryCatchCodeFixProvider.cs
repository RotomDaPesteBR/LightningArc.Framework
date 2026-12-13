using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC006 - removes a redundant try/catch that only maps exceptions to a
/// standardized Error/Result, splicing the try block's statements directly into the enclosing
/// scope in its place.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RedundantResultTryCatchCodeFixProvider))]
[Shared]
public class RedundantResultTryCatchCodeFixProvider : CodeFixProvider
{
    private const string _title = "Remove redundant try-catch";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [RedundantResultTryCatchAnalyzer.DiagnosticId];

    public sealed override FixAllProvider GetFixAllProvider() =>
        WellKnownFixAllProviders.BatchFixer;

    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (root == null)
        {
            return;
        }

        // The diagnostic location is the try keyword itself (a token, not a node span) — its
        // Parent is directly the TryStatementSyntax, so FindToken().Parent is the precise tool
        // here, same reasoning as the reference examples' member-access lookups.
        TextSpan diagnosticSpan = context.Diagnostics[0].Location.SourceSpan;
        SyntaxNode? node = root.FindToken(diagnosticSpan.Start).Parent;

        TryStatementSyntax? tryStatement =
            node as TryStatementSyntax ?? node?.FirstAncestorOrSelf<TryStatementSyntax>();

        if (tryStatement == null || !CanSplice(tryStatement))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _title,
                createChangedDocument: c => RemoveTryCatchAsync(context.Document, tryStatement, c),
                equivalenceKey: nameof(RedundantResultTryCatchCodeFixProvider)
            ),
            context.Diagnostics[0]
        );
    }

    /// <summary>
    /// Whether the try block's statements can replace the try statement without changing what
    /// any name means or how long a resource lives.
    /// </summary>
    private static bool CanSplice(TryStatementSyntax tryStatement)
    {
        // An embedded statement (e.g. under an if without braces) has room for one statement only.
        if (tryStatement.Parent is not BlockSyntax parentBlock)
        {
            return false;
        }

        // A using declaration disposes at the end of its scope: spliced into the parent block,
        // the resource would stay alive across the statements that follow the try.
        if (
            parentBlock.Statements.Last() != tryStatement
            && tryStatement.Block.Statements.Any(statement =>
                statement is LocalDeclarationStatementSyntax local && local.UsingKeyword != default
            )
        )
        {
            return false;
        }

        HashSet<string> movedNames =
        [
            .. tryStatement.Block.Statements.SelectMany(GetNamesDeclaredInEnclosingScope),
        ];

        if (movedNames.Count == 0)
        {
            return true;
        }

        // Another declaration of a moved name would no longer compile; another use of it refers
        // to a member today and would bind to the moved local instead.
        return !parentBlock
            .DescendantNodes(node => node != tryStatement)
            .Where(node => node != tryStatement)
            .Any(node =>
                GetDeclaredName(node) is { } declared && movedNames.Contains(declared)
                || IsSimpleNameUse(node, out string used) && movedNames.Contains(used)
            );
    }

    private static IEnumerable<string> GetNamesDeclaredInEnclosingScope(StatementSyntax statement) =>
        statement
            .DescendantNodesAndSelf(node =>
                node
                    is not (
                        BlockSyntax
                        or AnonymousFunctionExpressionSyntax
                        or LocalFunctionStatementSyntax
                    )
            )
            .Select(GetDeclaredName)
            .OfType<string>();

    private static string? GetDeclaredName(SyntaxNode node) =>
        node switch
        {
            VariableDeclaratorSyntax { Parent.Parent: not BaseFieldDeclarationSyntax } declarator =>
                declarator.Identifier.ValueText,
            SingleVariableDesignationSyntax designation => designation.Identifier.ValueText,
            ForEachStatementSyntax forEach => forEach.Identifier.ValueText,
            LocalFunctionStatementSyntax localFunction => localFunction.Identifier.ValueText,
            ParameterSyntax parameter => parameter.Identifier.ValueText,
            CatchDeclarationSyntax catchDeclaration => catchDeclaration.Identifier.ValueText,
            FromClauseSyntax from => from.Identifier.ValueText,
            _ => null,
        };

    private static bool IsSimpleNameUse(SyntaxNode node, out string name)
    {
        name = string.Empty;

        // "other.x", "other?.x" and "x: value" never bind to a local named x.
        if (
            node is not SimpleNameSyntax simpleName
            || node.Parent is NameColonSyntax or MemberBindingExpressionSyntax
            || node.Parent is MemberAccessExpressionSyntax access && access.Name == node
        )
        {
            return false;
        }

        name = simpleName.Identifier.ValueText;
        return true;
    }

    private static async Task<Document> RemoveTryCatchAsync(
        Document document,
        TryStatementSyntax tryStatement,
        CancellationToken cancellationToken
    )
    {
        SyntaxNode? root = await document
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);
        if (root == null)
        {
            return document;
        }

        SyntaxList<StatementSyntax> innerStatements = tryStatement.Block.Statements;

        if (innerStatements.Count == 0)
        {
            SyntaxNode? emptyResultRoot = root.RemoveNode(
                tryStatement,
                SyntaxRemoveOptions.KeepNoTrivia
            );
            return emptyResultRoot == null ? document : document.WithSyntaxRoot(emptyResultRoot);
        }

        // Preserve the try statement's own leading trivia (e.g. a comment directly above it) on
        // the first spliced-in statement, so it isn't silently dropped. Tag with
        // Formatter.Annotation so re-indentation matches the new (un-nested) scope rather than
        // keeping the try block's original one-level-deeper indentation.
        StatementSyntax first = innerStatements[0]
            .WithLeadingTrivia(tryStatement.GetLeadingTrivia())
            .WithAdditionalAnnotations(Formatter.Annotation);
        List<StatementSyntax> replacementStatements =
        [
            first,
            .. innerStatements
                .RemoveAt(0)
                .Select(s => s.WithAdditionalAnnotations(Formatter.Annotation)),
        ];

        SyntaxNode newRoot = root.ReplaceNode(tryStatement, replacementStatements);
        return document.WithSyntaxRoot(newRoot);
    }
}
