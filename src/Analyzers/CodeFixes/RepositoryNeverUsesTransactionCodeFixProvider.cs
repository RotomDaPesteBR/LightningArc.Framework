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
/// Code fix for LARC045 - passes <c>Transaction</c> to every database operation call of the
/// flagged class that does not pass a transaction yet. Calls for which the change would not
/// compile or would change meaning are skipped; the fix is not offered when none is left.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RepositoryNeverUsesTransactionCodeFixProvider))]
[Shared]
public class RepositoryNeverUsesTransactionCodeFixProvider : CodeFixProvider
{
    private const string _title = "Pass Transaction to every database call";
    private const string _equivalenceKey = "LARC045.PassTransactionEverywhere";

    /// <inheritdoc/>
    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [RepositoryNeverUsesTransactionAnalyzer.DiagnosticId];

    /// <inheritdoc/>
    public sealed override FixAllProvider GetFixAllProvider() =>
        WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc/>
    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        SemanticModel? semanticModel = await context
            .Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);

        // The diagnostic is reported on the class identifier.
        ClassDeclarationSyntax? classDeclaration = root
            ?.FindToken(context.Diagnostics[0].Location.SourceSpan.Start)
            .Parent as ClassDeclarationSyntax;
        if (classDeclaration == null || semanticModel == null)
        {
            return;
        }

        List<InvocationExpressionSyntax> calls = classDeclaration
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation =>
                semanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol
                    is IMethodSymbol method
                && DatabaseOperationRecognizer.IsDatabaseOperation(method)
                && !DatabaseOperationRecognizer.IsTransactionArgumentProvided(invocation, method)
            )
            .ToList();

        Document? newDocument = await TransactionPassing
            .TryPassTransactionAsync(context.Document, calls, context.CancellationToken)
            .ConfigureAwait(false);
        if (newDocument == null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _title,
                createChangedDocument: _ => Task.FromResult(newDocument),
                equivalenceKey: _equivalenceKey
            ),
            context.Diagnostics[0]
        );
    }
}
