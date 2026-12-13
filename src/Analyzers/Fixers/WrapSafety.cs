using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Decides whether a statement can be moved into an inserted <c>if</c> block.
/// </summary>
internal static class WrapSafety
{
    /// <summary>
    /// Determines whether wrapping <paramref name="statement"/> keeps the surrounding code
    /// compiling and bound the same way, and that <paramref name="access"/> is evaluated
    /// whenever the statement runs.
    /// </summary>
    public static bool CanWrap(
        StatementSyntax statement,
        MemberAccessExpressionSyntax access,
        SemanticModel model
    )
    {
        // A 'using' declaration would be disposed at the end of the new block.
        if (
            statement
                is not (
                    ExpressionStatementSyntax
                    or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: 0 }
                )
            // The 'else' would rebind to the inserted 'if'.
            || statement.Parent is IfStatementSyntax { Else: not null }
            || statement.Parent == null
            // The wrap would also skip the statement on paths that never read the access.
            || !IsDirectlyEvaluated(access, statement)
            // The receiver would be out of scope in the new condition.
            || UsesSymbolDeclaredIn(access.Expression, statement, model)
            // The new condition evaluates the receiver before everything in the statement.
            || !IsSideEffectFree(access.Expression, model)
            || IsAssignedIn(access.Expression, statement, model)
        )
        {
            return false;
        }

        return !DeclaresSymbolUsedLater(statement, model)
            && !LeavesVariableUnassigned(statement, model);
    }

    /// <summary>
    /// Determines whether running <paramref name="statement"/> itself always evaluates
    /// <paramref name="access"/>: it is not inside a nested statement, a lambda, a local
    /// function, a query, a <c>nameof</c> operand or a conditionally evaluated expression.
    /// </summary>
    public static bool IsDirectlyEvaluated(ExpressionSyntax access, StatementSyntax statement) =>
        access.FirstAncestorOrSelf<StatementSyntax>() == statement
        && statement is not LocalFunctionStatementSyntax
        && !access
            .Ancestors()
            .TakeWhile(node => node != statement)
            .Any(node =>
                node is QueryExpressionSyntax
                || ResultReturnContext.IsFunctionBoundary(node)
                || IsNameof(node)
            )
        && !IsConditionallyEvaluated(access, statement);

    /// <summary>
    /// Determines whether <paramref name="node"/> is a <c>nameof(...)</c> expression, whose
    /// operand is never evaluated and whose text is the result.
    /// </summary>
    public static bool IsNameof(SyntaxNode node) =>
        node
            is InvocationExpressionSyntax
            {
                Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" }
            };

    private static bool IsSideEffectFree(ExpressionSyntax expression, SemanticModel model) =>
        expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => IsSideEffectFree(
                parenthesized.Expression,
                model
            ),
            PostfixUnaryExpressionSyntax postfix
                when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) =>
                IsSideEffectFree(postfix.Operand, model),
            ThisExpressionSyntax or BaseExpressionSyntax => true,
            IdentifierNameSyntax => model.GetSymbolInfo(expression).Symbol
                is ILocalSymbol
                    or IParameterSymbol
                    or IFieldSymbol
                    or IPropertySymbol,
            MemberAccessExpressionSyntax member
                when member.IsKind(SyntaxKind.SimpleMemberAccessExpression) => model
                .GetSymbolInfo(member)
                .Symbol
                is IFieldSymbol
                    or IPropertySymbol
                && (
                    model.GetSymbolInfo(member.Expression).Symbol is INamespaceOrTypeSymbol
                    || IsSideEffectFree(member.Expression, model)
                ),
            _ => false,
        };

    private static bool IsAssignedIn(
        ExpressionSyntax receiver,
        StatementSyntax statement,
        SemanticModel model
    )
    {
        ISymbol[] read =
        [
            .. receiver
                .DescendantNodesAndSelf()
                .OfType<ExpressionSyntax>()
                .Select(e => model.GetSymbolInfo(e).Symbol)
                .OfType<ISymbol>(),
        ];

        return statement
            .DescendantNodes()
            .SelectMany(node =>
                node switch
                {
                    AssignmentExpressionSyntax { Left: TupleExpressionSyntax tuple } =>
                        tuple.Arguments.Select(a => a.Expression),
                    AssignmentExpressionSyntax assignment => [assignment.Left],
                    ArgumentSyntax argument when !argument.RefKindKeyword.IsKind(SyntaxKind.None) =>
                        [argument.Expression],
                    _ => Enumerable.Empty<ExpressionSyntax>(),
                }
            )
            .Any(target =>
                read.Contains(model.GetSymbolInfo(target).Symbol, SymbolEqualityComparer.Default)
            );
    }

    private static bool UsesSymbolDeclaredIn(
        ExpressionSyntax expression,
        StatementSyntax statement,
        SemanticModel model
    ) =>
        expression
            .DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Select(id => model.GetSymbolInfo(id).Symbol)
            .Where(symbol => symbol is ILocalSymbol or IRangeVariableSymbol or IParameterSymbol)
            .SelectMany(symbol => symbol!.DeclaringSyntaxReferences)
            .Any(reference => statement.Span.Contains(reference.Span));

    private static bool IsConditionallyEvaluated(
        ExpressionSyntax access,
        StatementSyntax statement
    ) =>
        access
            .AncestorsAndSelf()
            .TakeWhile(node => node != statement)
            .Any(node =>
                node.Parent switch
                {
                    ConditionalExpressionSyntax conditional => node != conditional.Condition,
                    BinaryExpressionSyntax binary => node == binary.Right
                        && binary.Kind()
                            is SyntaxKind.LogicalAndExpression
                                or SyntaxKind.LogicalOrExpression
                                or SyntaxKind.CoalesceExpression,
                    AssignmentExpressionSyntax assignment => node == assignment.Right
                        && assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression),
                    ConditionalAccessExpressionSyntax conditionalAccess => node
                        == conditionalAccess.WhenNotNull,
                    ForStatementSyntax loop => loop.Incrementors.Contains(node),
                    // The body runs first and may leave the loop.
                    DoStatementSyntax loop => node == loop.Condition,
                    SwitchExpressionArmSyntax or WhenClauseSyntax or CatchClauseSyntax => true,
                    _ => false,
                }
            );

    private static bool DeclaresSymbolUsedLater(StatementSyntax statement, SemanticModel model)
    {
        ISymbol[] declared =
        [
            .. statement
                .DescendantNodes()
                .Where(n => n is VariableDeclaratorSyntax or SingleVariableDesignationSyntax)
                .Select(n => model.GetDeclaredSymbol(n))
                .OfType<ISymbol>(),
        ];

        SyntaxNode scope = statement.Parent switch
        {
            // Sections of a switch share one declaration space.
            SwitchSectionSyntax section => section.Parent!,
            // Top-level locals are visible to every later global statement.
            GlobalStatementSyntax global => global.Parent!,
            SyntaxNode parent => parent,
            null => statement,
        };

        return declared.Length > 0
            && scope
                .DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(id => id.SpanStart >= statement.Span.End)
                .Any(id =>
                    declared.Contains(
                        model.GetSymbolInfo(id).Symbol,
                        SymbolEqualityComparer.Default
                    )
                );
    }

    private static bool LeavesVariableUnassigned(StatementSyntax statement, SemanticModel model)
    {
        DataFlowAnalysis? flow = model.AnalyzeDataFlow(statement);
        if (flow is not { Succeeded: true })
        {
            return true;
        }

        return flow
            .AlwaysAssigned.Except(flow.DefinitelyAssignedOnEntry, SymbolEqualityComparer.Default)
            .Except(flow.VariablesDeclared, SymbolEqualityComparer.Default)
            .Any(s =>
                s is IParameterSymbol { RefKind: RefKind.Out }
                || flow.ReadOutside.Contains(s, SymbolEqualityComparer.Default)
            );
    }
}
