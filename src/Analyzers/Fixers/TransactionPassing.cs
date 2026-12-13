using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Passes the <c>RepositoryBase</c> transaction to database operation calls, leaving alone every
/// call for which the change would not compile or would change meaning. Shared by the LARC041
/// and LARC045 code fixes.
/// </summary>
internal static class TransactionPassing
{
    /// <summary>
    /// Adds the <c>Transaction</c> argument to every eligible call of
    /// <paramref name="invocations"/>, in a single change.
    /// </summary>
    /// <param name="document">The document containing the calls.</param>
    /// <param name="invocations">Calls that do not pass a transaction yet.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The changed document, or <see langword="null"/> if no call is eligible.</returns>
    public static async Task<Document?> TryPassTransactionAsync(
        Document document,
        IEnumerable<InvocationExpressionSyntax> invocations,
        CancellationToken cancellationToken
    )
    {
        SemanticModel? semanticModel = await document
            .GetSemanticModelAsync(cancellationToken)
            .ConfigureAwait(false);
        if (semanticModel == null)
        {
            return null;
        }

        List<(InvocationExpressionSyntax, IParameterSymbol)> eligible = [];
        foreach (InvocationExpressionSyntax invocation in invocations)
        {
            if (
                semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol
                    is IMethodSymbol method
                && DatabaseOperationRecognizer.FindTransactionParameter(method)
                    is IParameterSymbol parameter
                && await IsSafeAsync(document, invocation, method, parameter, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                eligible.Add((invocation, parameter));
            }
        }

        if (eligible.Count == 0)
        {
            return null;
        }

        DocumentEditor editor = await DocumentEditor
            .CreateAsync(document, cancellationToken)
            .ConfigureAwait(false);
        foreach ((InvocationExpressionSyntax invocation, IParameterSymbol parameter) in eligible)
        {
            // Rewrite the current node, so that a change to a nested call is kept.
            editor.ReplaceNode(
                invocation,
                (current, _) =>
                    RepositoryTransactionCodeFixProvider.AddTransactionArgument(
                        (InvocationExpressionSyntax)current,
                        parameter
                    )
            );
        }

        return editor.GetChangedDocument();
    }

    /// <summary>
    /// Determines whether the changed call still compiles, still binds to
    /// <paramref name="method"/>, and passes the <c>RepositoryBase</c> transaction.
    /// </summary>
    private static async Task<bool> IsSafeAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        IParameterSymbol parameter,
        CancellationToken cancellationToken
    )
    {
        SyntaxNode? root = await document
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);
        if (root == null)
        {
            return false;
        }

        SyntaxAnnotation annotation = new();
        Document newDocument = document.WithSyntaxRoot(
            root.ReplaceNode(
                invocation,
                RepositoryTransactionCodeFixProvider
                    .AddTransactionArgument(invocation, parameter)
                    .WithAdditionalAnnotations(annotation)
            )
        );

        SyntaxNode? newRoot = await newDocument
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);
        SemanticModel? semanticModel = await newDocument
            .GetSemanticModelAsync(cancellationToken)
            .ConfigureAwait(false);
        InvocationExpressionSyntax? changed = newRoot
            ?.GetAnnotatedNodes(annotation)
            .OfType<InvocationExpressionSyntax>()
            .FirstOrDefault();
        if (changed == null || semanticModel == null)
        {
            return false;
        }

        // A local or member named "Transaction" may shadow the inherited field.
        ExpressionSyntax argument = changed.ArgumentList.Arguments.Last().Expression;
        if (
            semanticModel.GetSymbolInfo(argument, cancellationToken).Symbol
                is not IFieldSymbol field
            || field.ContainingType.ToDisplayString()
                != "LightningArc.Data.ADO.Repositories.RepositoryBase"
        )
        {
            return false;
        }

        // Compare by ID: symbols from the two compilations are never equal.
        return semanticModel.GetSymbolInfo(changed, cancellationToken).Symbol
                is IMethodSymbol newMethod
            && GetId(newMethod) == GetId(method)
            && semanticModel
                .GetDiagnostics(changed.Span, cancellationToken)
                .All(d => d.Severity != DiagnosticSeverity.Error);
    }

    private static string? GetId(IMethodSymbol method) =>
        (method.ReducedFrom ?? method).OriginalDefinition.GetDocumentationCommentId();
}
