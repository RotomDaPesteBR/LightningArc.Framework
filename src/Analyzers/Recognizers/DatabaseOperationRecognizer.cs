using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers;

/// <summary>
/// Shared predicate identifying a database-operation call: a Dapper extension
/// method (by name) or a method declared on <c>DbConnection</c>/<c>IDbConnection</c>.
/// Extracted from <c>RepositoryTransactionAnalyzer</c> (LARC041) so LARC045 can
/// reuse it without duplication.
/// </summary>
internal static class DatabaseOperationRecognizer
{
    private static readonly string[] DapperMethods =
    [
        "Query",
        "QueryAsync",
        "Execute",
        "ExecuteAsync",
        "QuerySingle",
        "QuerySingleAsync",
        "QueryFirst",
        "QueryFirstAsync",
        "QueryFirstOrDefault",
        "QueryFirstOrDefaultAsync",
        "QuerySingleOrDefault",
        "QuerySingleOrDefaultAsync",
    ];

    /// <summary>
    /// Determines whether <paramref name="method"/> is a database-operation call.
    /// </summary>
    public static bool IsDatabaseOperation(IMethodSymbol method)
    {
        // Check Dapper extension methods
        if (DapperMethods.Contains(method.Name))
        {
            return true;
        }

        // Check DbConnection methods
        if (
            method.ContainingType != null
            && (
                method.ContainingType.Name == "DbConnection"
                || method.ContainingType.Name == "IDbConnection"
            )
        )
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Finds the parameter of <paramref name="method"/> that receives a database transaction:
    /// one named <c>transaction</c> (case-insensitive) or typed as a <c>DbTransaction</c>.
    /// </summary>
    /// <param name="method">The called method.</param>
    /// <returns>The transaction parameter, or <see langword="null"/> if there is none.</returns>
    public static IParameterSymbol? FindTransactionParameter(IMethodSymbol method) =>
        method.Parameters.FirstOrDefault(p =>
            p.Name.Equals("transaction", StringComparison.OrdinalIgnoreCase)
            || p.Type.Name.Contains("DbTransaction")
        );

    /// <summary>
    /// Determines whether <paramref name="invocation"/> passes a transaction to
    /// <paramref name="method"/>, by name or by position.
    /// </summary>
    /// <param name="invocation">The call site.</param>
    /// <param name="method">The method bound by the call site.</param>
    public static bool IsTransactionArgumentProvided(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method
    )
    {
        IParameterSymbol? parameter = FindTransactionParameter(method);
        var arguments = invocation.ArgumentList.Arguments;

        // Check for a named argument targeting the transaction parameter
        var hasNamedTransaction = arguments.Any(a =>
            a.NameColon != null
            && (
                a.NameColon.Name.Identifier.ValueText == "transaction"
                || a.NameColon.Name.Identifier.ValueText == parameter?.Name
            )
        );
        if (hasNamedTransaction)
        {
            return true;
        }

        // Check for positional argument. A differently named argument at that position
        // targets another parameter, so it does not count.
        // (Even an explicit null counts: the user "provided" it.)
        return parameter != null
            && arguments.Count > parameter.Ordinal
            && arguments[parameter.Ordinal].NameColon == null;
    }
}
