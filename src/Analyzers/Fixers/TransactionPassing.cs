using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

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
        SyntaxNode? root = await document
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);
        SemanticModel? semanticModel = await document
            .GetSemanticModelAsync(cancellationToken)
            .ConfigureAwait(false);
        if (root == null || semanticModel == null)
        {
            return null;
        }

        List<Candidate> candidates = [];
        foreach (InvocationExpressionSyntax invocation in invocations)
        {
            if (
                semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol
                    is IMethodSymbol method
                && DatabaseOperationRecognizer.FindTransactionParameter(method)
                    is IParameterSymbol parameter
                && !ForeignConnection.IsUsedBy(
                    invocation,
                    method,
                    semanticModel,
                    cancellationToken
                )
            )
            {
                candidates.Add(new(invocation, method, parameter));
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        (Document changed, List<Candidate> safe) = await ApplyAsync(
                document,
                root,
                candidates,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (safe.Count == candidates.Count)
        {
            return changed;
        }

        if (safe.Count == 0)
        {
            return null;
        }

        // Dropping a call may change how the others bind, so verify the reduced set.
        (Document reduced, List<Candidate> verified) = await ApplyAsync(
                document,
                root,
                safe,
                cancellationToken
            )
            .ConfigureAwait(false);
        return verified.Count == safe.Count ? reduced : null;
    }

    /// <summary>
    /// Appends <c>&lt;parameter name&gt;: Transaction</c> to <paramref name="invocation"/>.
    /// </summary>
    /// <param name="invocation">The call to change.</param>
    /// <param name="parameter">The transaction parameter of the called method.</param>
    internal static InvocationExpressionSyntax AddTransactionArgument(
        InvocationExpressionSyntax invocation,
        IParameterSymbol parameter
    )
    {
        string name =
            SyntaxFacts.GetKeywordKind(parameter.Name) == SyntaxKind.None
                ? parameter.Name
                : "@" + parameter.Name;

        // Appended as a named argument — safe regardless of the target method's actual
        // parameter order, since named arguments don't need to match positional order.
        ArgumentSyntax transactionArgument = Argument(IdentifierName("Transaction"))
            .WithNameColon(NameColon(IdentifierName(name)));

        return invocation.WithArgumentList(
            invocation
                .ArgumentList.AddArguments(transactionArgument)
                .WithAdditionalAnnotations(Formatter.Annotation)
        );
    }

    /// <summary>
    /// Changes all of <paramref name="candidates"/> in one copy of the document, and returns it
    /// with the candidates whose changed call still compiles, still binds to the same method,
    /// and passes the <c>RepositoryBase</c> transaction.
    /// </summary>
    private static async Task<(Document, List<Candidate>)> ApplyAsync(
        Document document,
        SyntaxNode root,
        List<Candidate> candidates,
        CancellationToken cancellationToken
    )
    {
        Dictionary<SyntaxNode, Candidate> byNode = candidates.ToDictionary(c =>
            (SyntaxNode)c.Invocation
        );
        Document newDocument = document.WithSyntaxRoot(
            root.ReplaceNodes(
                candidates.Select(c => c.Invocation),
                // Rewrite the rewritten node, so that a change to a nested call is kept.
                (original, rewritten) =>
                    AddTransactionArgument(rewritten, byNode[original].Parameter)
                        .WithAdditionalAnnotations(byNode[original].Annotation)
            )
        );

        SyntaxNode? newRoot = await newDocument
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);
        SemanticModel? semanticModel = await newDocument
            .GetSemanticModelAsync(cancellationToken)
            .ConfigureAwait(false);
        if (newRoot == null || semanticModel == null)
        {
            return (document, []);
        }

        List<(Candidate Candidate, InvocationExpressionSyntax Call)> calls = candidates
            .Select(c =>
                (c, newRoot.GetAnnotatedNodes(c.Annotation).OfType<InvocationExpressionSyntax>().First())
            )
            .ToList();

        List<Candidate> safe = calls
            .Where(pair =>
                IsSafe(
                    pair.Call,
                    pair.Candidate.Method,
                    // An error inside a nested call belongs to that call, not to this one.
                    calls
                        .Where(other => other.Call != pair.Call && pair.Call.Contains(other.Call))
                        .Select(other => other.Call.Span)
                        .ToList(),
                    semanticModel,
                    cancellationToken
                )
            )
            .Select(pair => pair.Candidate)
            .ToList();

        return (newDocument, safe);
    }

    private static bool IsSafe(
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        List<Microsoft.CodeAnalysis.Text.TextSpan> nestedCalls,
        SemanticModel semanticModel,
        CancellationToken cancellationToken
    )
    {
        // A local or member named "Transaction" may shadow the inherited field.
        ExpressionSyntax argument = call.ArgumentList.Arguments.Last().Expression;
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
        return semanticModel.GetSymbolInfo(call, cancellationToken).Symbol
                is IMethodSymbol newMethod
            && GetId(newMethod) == GetId(method)
            && semanticModel
                .GetDiagnostics(call.Span, cancellationToken)
                .All(d =>
                    d.Severity != DiagnosticSeverity.Error
                    || nestedCalls.Any(span => span.Contains(d.Location.SourceSpan))
                );
    }

    private static string? GetId(IMethodSymbol method) =>
        (method.ReducedFrom ?? method).OriginalDefinition.GetDocumentationCommentId();

    /// <summary>
    /// A call to change, with what was bound for it before the change.
    /// </summary>
    private sealed class Candidate(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        IParameterSymbol parameter
    )
    {
        public InvocationExpressionSyntax Invocation { get; } = invocation;

        public IMethodSymbol Method { get; } = method;

        public IParameterSymbol Parameter { get; } = parameter;

        public SyntaxAnnotation Annotation { get; } = new();
    }
}
