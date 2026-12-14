using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LightningArc.Analyzers;

/// <summary>
/// LARC017 - Detects an <c>Error</c> (or derived type) created by an expression statement and
/// dropped, usually a missing <c>return</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class ErrorDiscardedAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The ID of the diagnostic.</summary>
    public const string DiagnosticId = "LARC017";

    /// <summary>The descriptor of the diagnostic.</summary>
    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Error is created and discarded",
        messageFormat: "This Error is created but never returned or stored",
        category: DiagnosticCategory.Usage,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: DiagnosticCategory.EditAndContinueTags,
        helpLinkUri: ResultDiscardedAnalyzer.HelpLinkBase + DiagnosticId + ".md"
    );

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compilationContext =>
        {
            ResultTypeRecognizer recognizer = ResultTypeRecognizer.Resolve(
                compilationContext.Compilation
            );
            if (!recognizer.IsAvailable)
            {
                return;
            }

            compilationContext.RegisterSyntaxNodeAction(
                nodeContext => AnalyzeExpressionStatement(nodeContext, recognizer),
                SyntaxKind.ExpressionStatement
            );
        });
    }

    private static void AnalyzeExpressionStatement(
        SyntaxNodeAnalysisContext context,
        ResultTypeRecognizer recognizer
    )
    {
        ExpressionSyntax expression = ((ExpressionStatementSyntax)context.Node).Expression;

        // Assignments ('_ =', '+=') consume the value; 'await' is not creation.
        if (
            expression
                is not (
                    InvocationExpressionSyntax
                    or BaseObjectCreationExpressionSyntax
                    or MemberAccessExpressionSyntax
                )
            || !recognizer.IsErrorType(
                context.SemanticModel.GetTypeInfo(expression, context.CancellationToken).Type
            )
        )
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, expression.GetLocation()));
    }
}
