using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC041 - adds the missing <c>Transaction</c> argument, named after the target's
/// transaction parameter, to a database operation call made from a <c>RepositoryBase</c>-derived
/// type. The fix is not offered when the resulting call would not compile or would change meaning.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RepositoryTransactionCodeFixProvider))]
[Shared]
public class RepositoryTransactionCodeFixProvider : CodeFixProvider
{
    private const string _title = "Pass Transaction to this call";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [RepositoryTransactionAnalyzer.DiagnosticId];

    // Not BatchFixer: the calls of a document are changed, and verified, together.
    public sealed override FixAllProvider GetFixAllProvider() =>
        FixAllProvider.Create(FixDocumentAsync, SequentialFixAll.Scopes);

    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (root == null)
        {
            return;
        }

        InvocationExpressionSyntax? invocation = FindInvocation(root, context.Diagnostics[0]);
        if (invocation == null)
        {
            return;
        }

        Document? newDocument = await TransactionPassing
            .TryPassTransactionAsync(context.Document, [invocation], context.CancellationToken)
            .ConfigureAwait(false);
        if (newDocument == null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _title,
                createChangedDocument: _ => Task.FromResult(newDocument),
                equivalenceKey: nameof(RepositoryTransactionCodeFixProvider)
            ),
            context.Diagnostics[0]
        );
    }

    private static InvocationExpressionSyntax? FindInvocation(
        SyntaxNode root,
        Diagnostic diagnostic
    )
    {
        // Diagnostic location is the whole invocation's span here, same as LARC040 — FindNode
        // resolves directly to the InvocationExpressionSyntax.
        SyntaxNode node = root.FindNode(
            diagnostic.Location.SourceSpan,
            getInnermostNodeForTie: true
        );

        return node as InvocationExpressionSyntax
            ?? node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
    }

    private static async Task<Document?> FixDocumentAsync(
        FixAllContext context,
        Document document,
        ImmutableArray<Diagnostic> diagnostics
    )
    {
        SyntaxNode? root = await document
            .GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (root == null)
        {
            return document;
        }

        IEnumerable<InvocationExpressionSyntax> invocations = diagnostics
            .Select(diagnostic => FindInvocation(root, diagnostic))
            .OfType<InvocationExpressionSyntax>()
            .Distinct();

        return await TransactionPassing
                .TryPassTransactionAsync(document, invocations, context.CancellationToken)
                .ConfigureAwait(false)
            ?? document;
    }
}
