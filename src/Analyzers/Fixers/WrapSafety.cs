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
    /// compiling and bound the same way.
    /// </summary>
    public static bool CanWrap(StatementSyntax statement, SemanticModel model)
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
        )
        {
            return false;
        }

        return !DeclaresSymbolUsedLater(statement, model)
            && !LeavesVariableUnassigned(statement, model);
    }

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

        // Sections of a switch share one declaration space.
        SyntaxNode scope = statement.Parent is SwitchSectionSyntax section
            ? section.Parent!
            : statement.Parent!;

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
