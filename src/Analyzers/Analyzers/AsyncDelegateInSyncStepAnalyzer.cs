using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LightningArc.Analyzers;

/// <summary>
/// LARC016 - Detects asynchronous work handed to a synchronous pipeline step: a <c>Map</c> whose
/// value is a Task, or a <c>Tap</c>/<c>OnFailure</c> delegate whose Task nobody awaits.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class AsyncDelegateInSyncStepAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The rule identifier.</summary>
    public const string DiagnosticId = "LARC016";

    /// <summary>The base address of the rule documentation pages.</summary>
    public const string HelpLinkBase =
        "https://github.com/RotomDaPesteBR/LightningArc.Framework/blob/main/docs/analyzers/";

    /// <summary>The LARC016 descriptor.</summary>
    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Async delegate passed to a synchronous Result step",
        messageFormat: "'{0}' does not await the delegate; use '{0}Async'",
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
            name?.Identifier.ValueText is not ("Map" or "Tap" or "OnFailure")
            || context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol
                is not IMethodSymbol method
        )
        {
            return;
        }

        string current = name.Identifier.ValueText;

        if (!ResultPipelineMethods.IsPipelineMethod(method, current))
        {
            return;
        }

        // Every synchronous Tap/OnFailure takes an Action, so a Task produced there is lost.
        bool dropsTask =
            current == "Map"
                ? ResultPipelineMethods.IsAwaitable(
                    ResultPipelineMethods.ResultValueType(method.ReturnType, recognizer)
                )
                : invocation.ArgumentList.Arguments.Any(argument =>
                    IsUnawaited(argument.Expression, context)
                );

        if (dropsTask)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(Rule, name.Identifier.GetLocation(), current)
            );
        }
    }

    /// <summary>
    /// Whether <paramref name="argument"/>, converted to an <c>Action</c>, starts work that
    /// nothing awaits. Assigning the Task (<c>_ = SaveAsync()</c>) is a deliberate choice.
    /// </summary>
    private static bool IsUnawaited(
        ExpressionSyntax argument,
        SyntaxNodeAnalysisContext context
    )
    {
        while (argument is ParenthesizedExpressionSyntax parenthesized)
        {
            argument = parenthesized.Expression;
        }

        return argument is AnonymousFunctionExpressionSyntax function
            && (
                function.Modifiers.Any(SyntaxKind.AsyncKeyword)
                || function.ExpressionBody is { } body
                    && body is not AssignmentExpressionSyntax
                    && ResultPipelineMethods.IsAwaitable(
                        context.SemanticModel.GetTypeInfo(body, context.CancellationToken).Type
                    )
            );
    }
}
