using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Recognizes calls made on a connection that is provably not the one that owns the
/// <c>RepositoryBase</c> transaction. Anything that cannot be proven foreign, such as a
/// parameter or the result of an unknown method, is not reported.
/// </summary>
internal static class ForeignConnection
{
    private const string _repositoryBase =
        "LightningArc.Data.ADO.Repositories.RepositoryBase";

    private const string _connectionFactory =
        "LightningArc.Data.ADO.Factories.IConnectionFactory";

    /// <summary>
    /// Determines whether <paramref name="invocation"/> runs on a foreign connection.
    /// </summary>
    /// <param name="invocation">The call site.</param>
    /// <param name="method">The method bound by the call site.</param>
    /// <param name="semanticModel">The model of the document containing the call.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    public static bool IsUsedBy(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        SemanticModel semanticModel,
        CancellationToken cancellationToken
    ) =>
        GetConnection(invocation, method) is ExpressionSyntax connection
        && IsForeign(connection, semanticModel, [], cancellationToken);

    /// <summary>
    /// Finds the expression providing the connection: the receiver, or the connection argument
    /// of a call in static form.
    /// </summary>
    private static ExpressionSyntax? GetConnection(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method
    )
    {
        if (method.ReducedFrom == null && method.IsStatic)
        {
            IParameterSymbol? parameter = method.Parameters.FirstOrDefault(p =>
                IsConnection(p.Type)
            );
            if (parameter == null)
            {
                return null;
            }

            SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
            ArgumentSyntax? argument =
                arguments.FirstOrDefault(a =>
                    a.NameColon?.Name.Identifier.ValueText == parameter.Name
                )
                ?? (
                    arguments.Count > parameter.Ordinal
                    && arguments[parameter.Ordinal].NameColon == null
                        ? arguments[parameter.Ordinal]
                        : null
                );
            return argument?.Expression;
        }

        return invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Expression,
            MemberBindingExpressionSyntax => invocation
                .Ancestors()
                .OfType<ConditionalAccessExpressionSyntax>()
                .FirstOrDefault(a => a.WhenNotNull.Span.Contains(invocation.Span))
                ?.Expression,
            _ => null,
        };
    }

    private static bool IsForeign(
        ExpressionSyntax expression,
        SemanticModel semanticModel,
        HashSet<ILocalSymbol> visited,
        CancellationToken cancellationToken
    )
    {
        bool Check(ExpressionSyntax inner) =>
            IsForeign(inner, semanticModel, visited, cancellationToken);

        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return Check(parenthesized.Expression);
            case PostfixUnaryExpressionSyntax postfix:
                return Check(postfix.Operand);
            case CastExpressionSyntax cast:
                return Check(cast.Expression);
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AsExpression):
                return Check(binary.Left);
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression):
                return Check(binary.Left) || Check(binary.Right);
            case ConditionalExpressionSyntax conditional:
                return Check(conditional.WhenTrue) || Check(conditional.WhenFalse);
            case SwitchExpressionSyntax switchExpression:
                return switchExpression.Arms.Any(arm => Check(arm.Expression));
            case AssignmentExpressionSyntax assignment:
                return Check(assignment.Right);
            case ConditionalAccessExpressionSyntax conditionalAccess:
                return Check(conditionalAccess.WhenNotNull);
            case AwaitExpressionSyntax awaitExpression:
                return Check(awaitExpression.Expression);
            case InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "ConfigureAwait"
                } configureAwait
            }:
                return Check(configureAwait.Expression);
        }

        if (expression is BaseObjectCreationExpressionSyntax)
        {
            return IsConnection(semanticModel.GetTypeInfo(expression, cancellationToken).Type);
        }

        ISymbol? symbol = semanticModel.GetSymbolInfo(expression, cancellationToken).Symbol;
        return symbol switch
        {
            IMethodSymbol method when expression is InvocationExpressionSyntax invocation =>
                IsForeignCall(invocation, method, semanticModel, cancellationToken),
            IFieldSymbol field => IsConnection(field.Type) && !IsRepositoryConnection(field),
            IPropertySymbol property => IsConnection(property.Type),
            ILocalSymbol local => visited.Add(local)
                && GetSources(local, semanticModel, cancellationToken).Any(Check),
            _ => false,
        };
    }

    private static bool IsForeignCall(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        SemanticModel semanticModel,
        CancellationToken cancellationToken
    )
    {
        if (method.Name is not ("GetConnection" or "GetConnectionAsync"))
        {
            return false;
        }

        // IConnectionFactory.GetConnection() always creates a connection of its own.
        if (method.Parameters.Length == 0 && IsConnectionFactory(method.ContainingType))
        {
            return true;
        }

        return invocation.ArgumentList.Arguments.Any(a =>
        {
            ExpressionSyntax value = a.Expression;
            while (value is PostfixUnaryExpressionSyntax postfix)
            {
                value = postfix.Operand;
            }

            return !value.IsKind(SyntaxKind.NullLiteralExpression)
                && !value.IsKind(SyntaxKind.DefaultLiteralExpression)
                && !value.IsKind(SyntaxKind.DefaultExpression)
                && IsConnectionFactory(
                    semanticModel.GetTypeInfo(value, cancellationToken).Type
                );
        });
    }

    /// <summary>
    /// The initializer of <paramref name="local"/> and every value assigned to it within the
    /// member that declares it.
    /// </summary>
    private static IEnumerable<ExpressionSyntax> GetSources(
        ILocalSymbol local,
        SemanticModel semanticModel,
        CancellationToken cancellationToken
    )
    {
        SyntaxNode? declaration = local
            .DeclaringSyntaxReferences.FirstOrDefault()
            ?.GetSyntax(cancellationToken);
        SyntaxNode? scope = declaration?.FirstAncestorOrSelf<MemberDeclarationSyntax>();
        if (declaration == null || scope == null)
        {
            yield break;
        }

        // Top-level statements are siblings: search all of them.
        if (scope is GlobalStatementSyntax && scope.Parent != null)
        {
            scope = scope.Parent;
        }

        if (declaration is VariableDeclaratorSyntax { Initializer.Value: var initializer })
        {
            yield return initializer;
        }

        bool IsLocal(SyntaxNode node) =>
            SymbolEqualityComparer.Default.Equals(
                node is SingleVariableDesignationSyntax
                    ? semanticModel.GetDeclaredSymbol(node, cancellationToken)
                    : semanticModel.GetSymbolInfo(node, cancellationToken).Symbol,
                local
            );

        foreach (
            AssignmentExpressionSyntax assignment in scope
                .DescendantNodes()
                .OfType<AssignmentExpressionSyntax>()
        )
        {
            if (assignment.Left is IdentifierNameSyntax name)
            {
                if (name.Identifier.ValueText == local.Name && IsLocal(name))
                {
                    yield return assignment.Right;
                }

                continue;
            }

            // Deconstruction: match the value at the position of the local.
            SeparatedSyntaxList<ArgumentSyntax> values =
                (assignment.Right as TupleExpressionSyntax)?.Arguments ?? default;
            int position = assignment.Left switch
            {
                TupleExpressionSyntax tuple => tuple
                    .Arguments.Select(a => a.Expression)
                    .ToList()
                    .FindIndex(e =>
                        IsLocal(e is DeclarationExpressionSyntax d ? d.Designation : e)
                    ),
                DeclarationExpressionSyntax
                {
                    Designation: ParenthesizedVariableDesignationSyntax designations
                } => designations.Variables.ToList().FindIndex(IsLocal),
                _ => -1,
            };
            if (position >= 0 && position < values.Count)
            {
                yield return values[position].Expression;
            }
        }
    }

    private static bool IsConnection(ITypeSymbol? type) =>
        Implements(type, "System.Data.IDbConnection");

    private static bool IsConnectionFactory(ITypeSymbol? type) =>
        Implements(type, _connectionFactory);

    private static bool Implements(ITypeSymbol? type, string interfaceName) =>
        type != null
        && (
            type.ToDisplayString().TrimEnd('?') == interfaceName
            || type.AllInterfaces.Any(i => i.ToDisplayString() == interfaceName)
        );

    private static bool IsRepositoryConnection(IFieldSymbol field) =>
        field.Name == "DbConnection"
        && field.ContainingType.ToDisplayString() == _repositoryBase;
}
