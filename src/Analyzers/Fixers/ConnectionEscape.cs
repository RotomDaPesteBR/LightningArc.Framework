using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Decides whether a connection can be released at the end of the statements that use it.
/// </summary>
internal static class ConnectionEscape
{
    /// <summary>
    /// Determines whether the connection, or something created from it, is captured, returned,
    /// stored, handed to something that may keep it or left running by
    /// <paramref name="statements"/>, or whether the local is written by them, so that releasing
    /// it after them could break its user or release the wrong object.
    /// </summary>
    /// <param name="statements">The statements following the acquisition, in one block.</param>
    /// <param name="connection">The local holding the connection.</param>
    /// <param name="model">The semantic model of the statements.</param>
    public static bool MayOutlive(
        IReadOnlyList<StatementSyntax> statements,
        ILocalSymbol connection,
        SemanticModel model
    )
    {
        DataFlowAnalysis? flow = model.AnalyzeDataFlow(
            statements[0],
            statements[statements.Count - 1]
        );
        if (
            flow is not { Succeeded: true }
            || flow.WrittenInside.Contains(connection, SymbolEqualityComparer.Default)
        )
        {
            return true;
        }

        // The connection and the locals that may hold on to it.
        HashSet<ISymbol> tracked = new(SymbolEqualityComparer.Default) { connection };
        SyntaxNode[] nodes = [.. statements.SelectMany(s => s.DescendantNodesAndSelf())];

        int count;
        do
        {
            count = tracked.Count;

            foreach (SyntaxNode node in nodes)
            {
                if (Escapes(node, statements, tracked, model))
                {
                    return true;
                }
            }
        } while (tracked.Count != count);

        return false;
    }

    // Also adds to 'tracked' the locals that 'node' makes hold the connection.
    private static bool Escapes(
        SyntaxNode node,
        IReadOnlyList<StatementSyntax> statements,
        HashSet<ISymbol> tracked,
        SemanticModel model
    )
    {
        if (node is ExpressionSyntax expression && IsLeftRunning(expression, tracked, model))
        {
            return true;
        }

        switch (node)
        {
            case AnonymousFunctionExpressionSyntax
                or LocalFunctionStatementSyntax
                or QueryExpressionSyntax:
                return References(node, tracked, model);

            case ReturnStatementSyntax { Expression: { } returned }:
                return Carries(returned, tracked, model);

            case YieldStatementSyntax { Expression: { } yielded }:
                return Carries(yielded, tracked, model);

            case InvocationExpressionSyntax call:
                return MayBeKept(call, call.ArgumentList, tracked, model);

            case BaseObjectCreationExpressionSyntax { ArgumentList: { } arguments }:
                return HasRefArgument(arguments)
                    && arguments.Arguments.Any(a => Carries(a.Expression, tracked, model));

            case VariableDeclaratorSyntax { Initializer.Value: { } value } declarator
                when Carries(value, tracked, model)
                    && model.GetDeclaredSymbol(declarator) is { } declared:
                tracked.Add(declared);
                return false;

            case AssignmentExpressionSyntax assignment
                when Carries(assignment.Right, tracked, model):
                return Stores(assignment, statements, tracked, model);

            case IsPatternExpressionSyntax test when Carries(test.Expression, tracked, model):
                TrackDesignations(test.Pattern, tracked, model);
                return false;

            case SwitchStatementSyntax choice when Carries(choice.Expression, tracked, model):
                foreach (SwitchLabelSyntax label in choice.Sections.SelectMany(s => s.Labels))
                {
                    TrackDesignations(label, tracked, model);
                }

                return false;

            case SwitchExpressionSyntax choice
                when Carries(choice.GoverningExpression, tracked, model):
                foreach (SwitchExpressionArmSyntax arm in choice.Arms)
                {
                    TrackDesignations(arm.Pattern, tracked, model);
                }

                return false;

            case ForEachStatementSyntax loop
                when Carries(loop.Expression, tracked, model)
                    && model.GetDeclaredSymbol(loop) is ILocalSymbol item
                    && TypeCarries(item.Type, depth: 0):
                tracked.Add(item);
                return false;

            default:
                return false;
        }
    }

    private static void TrackDesignations(
        SyntaxNode pattern,
        HashSet<ISymbol> tracked,
        SemanticModel model
    )
    {
        foreach (
            SingleVariableDesignationSyntax designation in pattern
                .DescendantNodesAndSelf()
                .OfType<SingleVariableDesignationSyntax>()
        )
        {
            if (
                model.GetDeclaredSymbol(designation) is ILocalSymbol local
                && TypeCarries(local.Type, depth: 0)
            )
            {
                tracked.Add(local);
            }
        }
    }

    // A value may only be stored in a local of the statements, or in a member of a new one.
    private static bool Stores(
        AssignmentExpressionSyntax assignment,
        IReadOnlyList<StatementSyntax> statements,
        HashSet<ISymbol> tracked,
        SemanticModel model
    )
    {
        ExpressionSyntax? target = assignment.Left;

        if (assignment.Parent is InitializerExpressionSyntax { Parent: ExpressionSyntax created })
        {
            // 'new X { Member = value }': what matters is where the new object goes.
            while (
                created.Parent
                    is ParenthesizedExpressionSyntax
                        or CastExpressionSyntax
                        or PostfixUnaryExpressionSyntax
            )
            {
                created = (ExpressionSyntax)created.Parent;
            }

            switch (created.Parent)
            {
                // The declarator is tracked because its value holds the connection.
                case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax }:
                    return false;
                case AssignmentExpressionSyntax outer:
                    target = outer.Left;
                    break;
                default:
                    return true;
            }
        }
        else if (target is MemberAccessExpressionSyntax member)
        {
            target = member.Expression;

            // Any other local may be an alias of an object that outlives the statements.
            if (
                model.GetSymbolInfo(target).Symbol is not ILocalSymbol owner
                || !IsNewObject(owner, statements, tracked, model)
            )
            {
                return true;
            }
        }

        if (
            model.GetSymbolInfo(target).Symbol is not ILocalSymbol local
            || !local.DeclaringSyntaxReferences.Any(r =>
                statements.Any(s => s.Span.Contains(r.Span))
            )
        )
        {
            return true;
        }

        tracked.Add(local);
        return false;
    }

    // Declared with 'new ...' or a call on a tracked value, and never assigned again.
    private static bool IsNewObject(
        ILocalSymbol local,
        IReadOnlyList<StatementSyntax> statements,
        HashSet<ISymbol> tracked,
        SemanticModel model
    )
    {
        // foreach and pattern variables have no declarator.
        if (
            local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                is not VariableDeclaratorSyntax { Initializer.Value: { } value }
        )
        {
            return false;
        }

        while (true)
        {
            ExpressionSyntax? inner = value switch
            {
                ParenthesizedExpressionSyntax parenthesized => parenthesized.Expression,
                CastExpressionSyntax cast => cast.Expression,
                PostfixUnaryExpressionSyntax postfix => postfix.Operand,
                AwaitExpressionSyntax awaited => awaited.Expression,
                InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "ConfigureAwait"
                    } configured
                } => configured.Expression,
                _ => null,
            };

            if (inner == null)
            {
                break;
            }

            value = inner;
        }

        bool isNew =
            value is BaseObjectCreationExpressionSyntax
            || value
                is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax call
                }
                && Holds(call.Expression, tracked, model);

        return isNew
            && !statements
                .SelectMany(s => s.DescendantNodes())
                .OfType<AssignmentExpressionSyntax>()
                .SelectMany(a => a.Left.DescendantNodesAndSelf())
                .Any(target =>
                    target is IdentifierNameSyntax
                    && target.Parent is not MemberAccessExpressionSyntax
                    && SymbolEqualityComparer.Default.Equals(
                        model.GetSymbolInfo(target).Symbol,
                        local
                    )
                );
    }

    // Collections, fields, properties, parameters and ref/out arguments can all keep a value.
    private static bool MayBeKept(
        InvocationExpressionSyntax call,
        ArgumentListSyntax arguments,
        HashSet<ISymbol> tracked,
        SemanticModel model
    )
    {
        if (!arguments.Arguments.Any(a => Carries(a.Expression, tracked, model)))
        {
            return false;
        }

        if (HasRefArgument(arguments))
        {
            return true;
        }

        string? name = call.Expression switch
        {
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            _ => null,
        };

        if (
            name is "Add" or "AddRange" or "Enqueue" or "Push" or "Insert" or "TryAdd"
            || name?.StartsWith("Set", System.StringComparison.Ordinal) == true
        )
        {
            return true;
        }

        ExpressionSyntax? receiver = call.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Expression,
            MemberBindingExpressionSyntax => call
                .Ancestors()
                .OfType<ConditionalAccessExpressionSyntax>()
                .FirstOrDefault()
                ?.Expression,
            _ => null,
        };

        return receiver != null
            && model.GetSymbolInfo(receiver).Symbol
                is IFieldSymbol
                    or IPropertySymbol
                    or IParameterSymbol { IsThis: false };
    }

    private static bool HasRefArgument(ArgumentListSyntax arguments) =>
        arguments.Arguments.Any(a =>
            a.RefKindKeyword.IsKind(SyntaxKind.OutKeyword)
            || a.RefKindKeyword.IsKind(SyntaxKind.RefKeyword)
        );

    // A task involving the connection has to finish where it is created.
    private static bool IsLeftRunning(
        ExpressionSyntax expression,
        HashSet<ISymbol> tracked,
        SemanticModel model
    )
    {
        if (
            expression is ParenthesizedExpressionSyntax
            || !IsAwaitable(model.GetTypeInfo(expression).Type)
            || !References(expression, tracked, model)
        )
        {
            return false;
        }

        ExpressionSyntax value = expression;
        while (
            value.Parent is ParenthesizedExpressionSyntax
            || value.Parent is PostfixUnaryExpressionSyntax postfix
                && postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            value = (ExpressionSyntax)value.Parent;
        }

        return value.Parent switch
        {
            AwaitExpressionSyntax => false,
            // The awaitable these return is checked in turn.
            MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "ConfigureAwait" or "AsTask",
                Parent: InvocationExpressionSyntax
            } => false,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Result" } => false,
            // A timeout or token would let Wait return before the task ends.
            MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "Wait",
                Parent: InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 }
            } => false,
            MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "GetAwaiter",
                Parent: InvocationExpressionSyntax
                {
                    Parent: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetResult" }
                }
            } => false,
            _ => true,
        };
    }

    private static bool IsAwaitable(ITypeSymbol? type) =>
        type
            is {
                Name: "Task"
                    or "ValueTask"
                    or "ConfiguredTaskAwaitable"
                    or "ConfiguredValueTaskAwaitable"
            }
        && type.ContainingNamespace.ToDisplayString()
            is "System.Threading.Tasks" or "System.Runtime.CompilerServices";

    private static bool References(
        SyntaxNode node,
        ICollection<ISymbol> tracked,
        SemanticModel model
    ) =>
        node.DescendantNodesAndSelf(n => !WrapSafety.IsNameof(n))
            .OfType<IdentifierNameSyntax>()
            .Any(id =>
                model.GetSymbolInfo(id).Symbol is { } symbol && tracked.Contains(symbol)
            );

    // True when the value of 'expression' may still need the connection after the block ends.
    private static bool Carries(
        ExpressionSyntax expression,
        ICollection<ISymbol> tracked,
        SemanticModel model
    ) =>
        References(expression, tracked, model)
        && (
            Holds(expression, tracked, model)
            || TypeCarries(model.GetTypeInfo(expression).Type, depth: 0)
        );

    // True when the value is a tracked local itself, or a new object given one directly.
    private static bool Holds(
        SyntaxNode node,
        ICollection<ISymbol> tracked,
        SemanticModel model
    ) =>
        node switch
        {
            IdentifierNameSyntax => model.GetSymbolInfo(node).Symbol is { } symbol
                && tracked.Contains(symbol),
            ParenthesizedExpressionSyntax
            or CastExpressionSyntax
            or PostfixUnaryExpressionSyntax
            or ConditionalExpressionSyntax
            or BinaryExpressionSyntax
            or BaseObjectCreationExpressionSyntax
            or AnonymousObjectCreationExpressionSyntax
            or ArrayCreationExpressionSyntax
            or ImplicitArrayCreationExpressionSyntax
            or TupleExpressionSyntax
            or ArgumentListSyntax
            or ArgumentSyntax
            or InitializerExpressionSyntax
            or AnonymousObjectMemberDeclaratorSyntax
            or AssignmentExpressionSyntax => node
                .ChildNodes()
                .Any(child => Holds(child, tracked, model)),
            // C# 12 collection expressions and their elements.
            _ when node.Kind().ToString() is "CollectionExpression" or "ExpressionElement" => node
                .ChildNodes()
                .Any(child => Holds(child, tracked, model)),
            _ => false,
        };

    private static bool TypeCarries(ITypeSymbol? type, int depth)
    {
        if (type == null || depth > 3)
        {
            return true;
        }

        if (
            type.TypeKind == TypeKind.Enum
            || type.SpecialType
                is >= SpecialType.System_Boolean
                    and <= SpecialType.System_String
                    or SpecialType.System_DateTime
        )
        {
            return false;
        }

        if (
            type.SpecialType == SpecialType.System_Object
            || type.TypeKind
                is TypeKind.Interface
                    or TypeKind.Delegate
                    or TypeKind.Dynamic
                    or TypeKind.TypeParameter
                    or TypeKind.Error
            || IsAwaitable(type)
            || type.AllInterfaces.Any(i => i.Name is "IDisposable" or "IAsyncDisposable")
        )
        {
            return true;
        }

        return type switch
        {
            IArrayTypeSymbol array => TypeCarries(array.ElementType, depth + 1),
            INamedTypeSymbol named => named.TypeArguments.Any(a => TypeCarries(a, depth + 1))
                || HasDataMember(named),
            _ => true,
        };
    }

    // A class that takes or exposes a connection, command, reader or transaction may keep it.
    private static bool HasDataMember(INamedTypeSymbol type)
    {
        for (
            INamedTypeSymbol? current = type;
            current is { SpecialType: not SpecialType.System_Object };
            current = current.BaseType
        )
        {
            foreach (ISymbol member in current.GetMembers())
            {
                bool holds = member switch
                {
                    IFieldSymbol field => IsDataType(field.Type),
                    IPropertySymbol property => IsDataType(property.Type),
                    IMethodSymbol { MethodKind: MethodKind.Constructor } constructor =>
                        constructor.Parameters.Any(p => IsDataType(p.Type)),
                    _ => false,
                };

                if (holds)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The Db* base classes and their subclasses implement these.
    private static bool IsDataType(ITypeSymbol type) =>
        type.AllInterfaces.Add(type as INamedTypeSymbol ?? type.BaseType!)
            .Any(i =>
                i?.Name is "IDbConnection" or "IDbCommand" or "IDataReader" or "IDbTransaction"
                && i.ContainingNamespace.ToDisplayString() == "System.Data"
            );
}