using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers;

/// <summary>
/// A value proven to be in a failure state.
/// </summary>
/// <param name="symbol">The symbol checked by the guard condition.</param>
/// <param name="receiver">The expression the guard condition reads it through.</param>
/// <param name="body">The then-branch of the guard.</param>
internal readonly struct FailureGuard(
    ISymbol symbol,
    ExpressionSyntax receiver,
    StatementSyntax body
)
{
    /// <summary>The then-branch of the guard, where the failure was proven.</summary>
    public StatementSyntax Body { get; } = body;

    /// <summary>The symbol checked by the guard condition.</summary>
    public ISymbol Symbol { get; } = symbol;

    /// <summary>The expression the guard condition reads it through, e.g. <c>other.Last</c>.</summary>
    public ExpressionSyntax Receiver { get; } = receiver;
}

/// <summary>
/// Shared resolution of "failure guard" variables: <c>Result</c>/<c>Error</c>
/// values proven to be in a failure state by an enclosing
/// <c>if (x.IsFailure)</c> / <c>if (!x.IsSuccess)</c> check. Used by both the
/// LARC005 analyzer and its code fix so the guard-derivation logic lives in
/// exactly one place.
/// </summary>
internal static class FailureGuardResolver
{
    /// <summary>
    /// Finds the values proven to be in a failure state at the point of
    /// <paramref name="expression"/>, by walking outward to the enclosing
    /// method/lambda/local-function boundary and collecting one guard per
    /// failure-guard <c>if</c> whose then-branch encloses it. The condition and
    /// the <c>else</c> branch of such an <c>if</c> prove no failure.
    /// </summary>
    public static ImmutableArray<FailureGuard> FindActiveFailureGuards(
        ExpressionSyntax expression,
        SemanticModel semanticModel
    )
    {
        var results = ImmutableArray.CreateBuilder<FailureGuard>();
        SyntaxNode child = expression;
        var current = expression.Parent;

        while (current != null)
        {
            if (current is IfStatementSyntax ifStmt && child == ifStmt.Statement)
            {
                // We are looking for guards that prove a variable is in a failure state
                ExpressionSyntax? receiver = GetGuardedReceiver(ifStmt.Condition);
                if (
                    receiver != null
                    && semanticModel.GetSymbolInfo(receiver).Symbol is { } symbol
                )
                {
                    results.Add(new FailureGuard(symbol, receiver, ifStmt.Statement));
                }
            }
            // Add more guard types if needed (switch, etc.)

            if (
                current
                is MethodDeclarationSyntax
                    or LocalFunctionStatementSyntax
                    or AnonymousFunctionExpressionSyntax
            )
            {
                break;
            }

            child = current;
            current = current.Parent;
        }

        return results.ToImmutable();
    }

    private static ExpressionSyntax? GetGuardedReceiver(ExpressionSyntax condition)
    {
        // result.IsFailure
        if (
            condition is MemberAccessExpressionSyntax memberAccess
            && memberAccess.Name.Identifier.ValueText == "IsFailure"
        )
        {
            return memberAccess.Expression;
        }

        // !result.IsSuccess
        if (
            condition is PrefixUnaryExpressionSyntax prefix
            && prefix.IsKind(SyntaxKind.LogicalNotExpression)
            && prefix.Operand is MemberAccessExpressionSyntax negated
            && negated.Name.Identifier.ValueText == "IsSuccess"
        )
        {
            return negated.Expression;
        }

        return null;
    }
}
