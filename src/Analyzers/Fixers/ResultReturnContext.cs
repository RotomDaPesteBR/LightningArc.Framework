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
    /// <c>Task&lt;X&gt;</c>/<c>ValueTask&lt;X&gt;</c> of one of those.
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

        // Exact types only: an 'Error' does not convert to a type derived from 'Error' or 'Result'.
        return SymbolEqualityComparer.Default.Equals(returnType, recognizer.ErrorType)
            || SymbolEqualityComparer.Default.Equals(returnType, recognizer.ResultType)
            || SymbolEqualityComparer.Default.Equals(
                returnType.OriginalDefinition,
                model.Compilation.GetTypeByMetadataName("LightningArc.Results.Result`1")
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
