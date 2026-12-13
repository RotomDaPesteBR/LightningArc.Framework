using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Answers questions about the return type of the function surrounding a syntax node.
/// </summary>
internal static class ResultReturnContext
{
    /// <summary>
    /// Determines whether <c>return someError;</c> compiles at <paramref name="node"/>: the
    /// nearest enclosing function is not an iterator and returns <c>Result</c>,
    /// <c>Result&lt;U&gt;</c> or <c>Error</c>, or is <c>async</c> and returns a
    /// <c>Task&lt;X&gt;</c>/<c>ValueTask&lt;X&gt;</c> of one of those. <c>Result&lt;Error&gt;</c> is
    /// excluded: an <c>Error</c> converts to it both as the value and as the failure (CS0457).
    /// </summary>
    public static bool CanReturnError(
        SyntaxNode node,
        SemanticModel model,
        ResultTypeRecognizer recognizer
    )
    {
        SyntaxNode? function = node.Ancestors().FirstOrDefault(IsFunctionBoundary);
        if (function == null)
        {
            return false;
        }

        ISymbol? symbol = function is AnonymousFunctionExpressionSyntax lambda
            ? model.GetSymbolInfo(lambda).Symbol
            : model.GetDeclaredSymbol(function);

        if (symbol is not IMethodSymbol method || ContainsYield(function))
        {
            return false;
        }

        ITypeSymbol returnType = method.ReturnType;
        if (method.IsAsync)
        {
            if (
                returnType is not INamedTypeSymbol { TypeArguments.Length: 1 } task
                || task.Name is not ("Task" or "ValueTask")
                || task.ContainingNamespace.ToDisplayString() != "System.Threading.Tasks"
            )
            {
                return false;
            }

            returnType = task.TypeArguments[0];
        }

        if (
            returnType is INamedTypeSymbol { TypeArguments.Length: 1 } result
            && SymbolEqualityComparer.Default.Equals(
                result.TypeArguments[0],
                recognizer.ErrorType
            )
        )
        {
            return false;
        }

        // Exact types only: an 'Error' does not convert to a type derived from 'Error' or 'Result'.
        return SymbolEqualityComparer.Default.Equals(returnType, recognizer.ErrorType)
            || SymbolEqualityComparer.Default.Equals(returnType, recognizer.ResultType)
            || SymbolEqualityComparer.Default.Equals(
                returnType.OriginalDefinition,
                model.Compilation.GetTypeByMetadataName("LightningArc.Results.Result`1")
            );
    }

    /// <summary>
    /// Determines whether a <c>return someError;</c> can be inserted next to
    /// <paramref name="statement"/>: <see cref="CanReturnError"/> holds, the statement is not
    /// inside a <c>finally</c> block, the function does not return by reference, and every
    /// <c>out</c> parameter is assigned at the insertion point.
    /// </summary>
    /// <param name="statement">The statement the <c>return</c> is inserted next to.</param>
    /// <param name="afterStatement">
    /// True to insert after <paramref name="statement"/>, false to insert before it.
    /// </param>
    /// <param name="model">The semantic model of the statement's tree.</param>
    /// <param name="recognizer">The Result types of the compilation.</param>
    public static bool CanInsertReturn(
        StatementSyntax statement,
        bool afterStatement,
        SemanticModel model,
        ResultTypeRecognizer recognizer
    )
    {
        if (!CanReturnError(statement, model, recognizer))
        {
            return false;
        }

        SyntaxNode function = statement.Ancestors().First(IsFunctionBoundary);

        // 'return' cannot leave a 'finally' block.
        if (statement.Ancestors().TakeWhile(n => n != function).Any(n => n is FinallyClauseSyntax))
        {
            return false;
        }

        IMethodSymbol? method = (
            function is AnonymousFunctionExpressionSyntax
                ? model.GetSymbolInfo(function).Symbol
                : model.GetDeclaredSymbol(function)
        ) as IMethodSymbol;

        if (method == null || method.ReturnsByRef || method.ReturnsByRefReadonly)
        {
            return false;
        }

        DataFlowAnalysis? flow = model.AnalyzeDataFlow(statement);
        return flow is { Succeeded: true }
            && method
                .Parameters.Where(p => p.RefKind == RefKind.Out)
                .All(p =>
                    flow.DefinitelyAssignedOnEntry.Contains(p, SymbolEqualityComparer.Default)
                    || afterStatement
                        && flow.AlwaysAssigned.Contains(p, SymbolEqualityComparer.Default)
                );
    }

    /// <summary>
    /// Determines whether <paramref name="node"/> starts a body with its own return type.
    /// </summary>
    public static bool IsFunctionBoundary(SyntaxNode node) =>
        node
            is BaseMethodDeclarationSyntax
                or LocalFunctionStatementSyntax
                or AnonymousFunctionExpressionSyntax
                or AccessorDeclarationSyntax;

    private static bool ContainsYield(SyntaxNode function) =>
        function
            .DescendantNodes(n => n == function || !IsFunctionBoundary(n))
            .OfType<YieldStatementSyntax>()
            .Any();
}
