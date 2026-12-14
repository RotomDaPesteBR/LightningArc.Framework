using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LightningArc.Analyzers;

/// <summary>
/// LARC009 - Detects a <c>Map</c>/<c>MapAsync</c> pipeline step whose value is itself a Result,
/// which nests the Results instead of propagating the inner failure.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class NestedResultMapAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The rule identifier.</summary>
    public const string DiagnosticId = "LARC009";

    /// <summary>The base address of the rule documentation pages.</summary>
    public const string HelpLinkBase =
        "https://github.com/RotomDaPesteBR/LightningArc.Framework/blob/main/docs/analyzers/";

    /// <summary>The LARC009 descriptor.</summary>
    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Map returns a nested Result",
        messageFormat: "'{0}' produces a nested Result; use '{1}' so the inner failure propagates",
        category: DiagnosticCategory.Usage,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: DiagnosticCategory.EditAndContinueTags,
        helpLinkUri: HelpLinkBase + DiagnosticId + ".md"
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
                nodeContext => AnalyzeInvocation(nodeContext, recognizer),
                SyntaxKind.InvocationExpression
            );
        });
    }

    private static void AnalyzeInvocation(
        SyntaxNodeAnalysisContext context,
        ResultTypeRecognizer recognizer
    )
    {
        InvocationExpressionSyntax invocation = (InvocationExpressionSyntax)context.Node;

        SimpleNameSyntax? name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };

        if (
            name?.Identifier.ValueText is not ("Map" or "MapAsync")
            || context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol
                is not IMethodSymbol method
        )
        {
            return;
        }

        string current = name.Identifier.ValueText;

        if (
            !ResultPipelineMethods.IsPipelineMethod(method, current)
            || !recognizer.IsResultType(
                ResultPipelineMethods.ResultValueType(method.ReturnType, recognizer)
            )
        )
        {
            return;
        }

        context.ReportDiagnostic(
            Diagnostic.Create(
                Rule,
                name.Identifier.GetLocation(),
                current,
                current == "Map" ? "Bind" : "BindAsync"
            )
        );
    }
}
