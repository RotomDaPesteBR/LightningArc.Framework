using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace LightningArc.Analyzers;

/// <summary>
/// LARC060 - Detects when a Minimal API endpoint returns a Result or Result of T
/// (directly or through a task) without calling .ToEndpointResult(), which leads to default
/// JSON serialization.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class MinimalApiResultMappingAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "LARC060";
    public const string HelpLinkBase =
        "https://github.com/RotomDaPesteBR/LightningArc.Framework/blob/main/docs/analyzers/";

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Missing .ToEndpointResult() in Minimal API",
        messageFormat: "Minimal API endpoints returning Result or Result<TValue> should use '.ToEndpointResult()' to ensure correct HTTP status code mapping",
        category: DiagnosticCategory.Usage,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: DiagnosticCategory.EditAndContinueTags,
        helpLinkUri: HelpLinkBase + DiagnosticId + ".md"
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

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
                nodeContext => AnalyzeLambda(nodeContext, recognizer),
                SyntaxKind.SimpleLambdaExpression
            );
            compilationContext.RegisterSyntaxNodeAction(
                nodeContext => AnalyzeLambda(nodeContext, recognizer),
                SyntaxKind.ParenthesizedLambdaExpression
            );
            compilationContext.RegisterSyntaxNodeAction(
                nodeContext => AnalyzeMethodGroups(nodeContext, recognizer),
                SyntaxKind.InvocationExpression
            );
        });
    }

    private static void AnalyzeLambda(
        SyntaxNodeAnalysisContext context,
        ResultTypeRecognizer recognizer
    )
    {
        LambdaExpressionSyntax lambda = (LambdaExpressionSyntax)context.Node;

        // Is this lambda an argument to a MapXxx method? A lambda declared inside another
        // lambda or a statement of the handler is not the handler itself.
        var argument = lambda
            .Ancestors()
            .TakeWhile(a => a is not (StatementSyntax or AnonymousFunctionExpressionSyntax))
            .OfType<ArgumentSyntax>()
            .FirstOrDefault();
        if (argument?.Parent?.Parent is not InvocationExpressionSyntax invocation)
        {
            return;
        }

        if (!IsMapInvocation(context, invocation))
        {
            return;
        }

        ITypeSymbol? delegateReturnType =
            context.SemanticModel.GetTypeInfo(lambda, context.CancellationToken).ConvertedType
                is INamedTypeSymbol { DelegateInvokeMethod: { } invoke }
                ? invoke.ReturnType
                : null;

        // A void or non-generic Task delegate (e.g. RequestDelegate) discards the value.
        if (delegateReturnType != null && IsDiscarding(delegateReturnType))
        {
            return;
        }

        // But NOT if it's already an EndpointResult or IResult
        if (
            delegateReturnType != null
            && IsHttpResultType(ResultTypeRecognizer.UnwrapTask(delegateReturnType)!)
        )
        {
            return;
        }

        ITypeSymbol? lambdaReturnType = (
            context.SemanticModel.GetSymbolInfo(lambda, context.CancellationToken).Symbol
                as IMethodSymbol
        )?.ReturnType;

        bool isResultReturn =
            IsResultOrTaskOfResult(recognizer, delegateReturnType)
            || IsResultOrTaskOfResult(recognizer, lambdaReturnType);

        // Fallback: check the expression directly.
        if (!isResultReturn && lambda.ExpressionBody != null)
        {
            ITypeSymbol? bodyType = context
                .SemanticModel.GetTypeInfo(lambda.ExpressionBody, context.CancellationToken)
                .Type;

            // An async lambda returning a task yields a nested task, not a Result.
            isResultReturn = lambda.AsyncKeyword.IsKind(SyntaxKind.None)
                ? IsResultOrTaskOfResult(recognizer, bodyType)
                : recognizer.IsResultType(bodyType);
        }

        // Check syntax for .ToEndpointResult() call as a final guard
        if (isResultReturn && !lambda.ToString().Contains(".ToEndpointResult("))
        {
            // Only the arrow is marked; the code fix finds the lambda in the additional location.
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Rule,
                    lambda.ArrowToken.GetLocation(),
                    additionalLocations: [lambda.GetLocation()]
                )
            );
        }
    }

    // A method group passed as the handler has no body to rewrite, but serializes the same way.
    private static void AnalyzeMethodGroups(
        SyntaxNodeAnalysisContext context,
        ResultTypeRecognizer recognizer
    )
    {
        InvocationExpressionSyntax invocation = (InvocationExpressionSyntax)context.Node;

        List<ExpressionSyntax> candidates = invocation
            .ArgumentList.Arguments.Select(a => a.Expression)
            .Where(e => e is SimpleNameSyntax or MemberAccessExpressionSyntax)
            .ToList();

        if (candidates.Count == 0 || !IsMapInvocation(context, invocation))
        {
            return;
        }

        foreach (ExpressionSyntax candidate in candidates)
        {
            // A method group converted to Delegate is reported as a single candidate rather
            // than as the symbol.
            SymbolInfo info = context.SemanticModel.GetSymbolInfo(
                candidate,
                context.CancellationToken
            );
            ISymbol? symbol =
                info.Symbol
                ?? (info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] : null);

            if (
                symbol is not IMethodSymbol method
                || !IsResultOrTaskOfResult(recognizer, method.ReturnType)
                || context
                    .SemanticModel.GetTypeInfo(candidate, context.CancellationToken)
                    .ConvertedType
                    is INamedTypeSymbol { DelegateInvokeMethod: { } invoke }
                    && IsDiscarding(invoke.ReturnType)
            )
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(Rule, candidate.GetLocation()));
        }
    }

    private static bool IsResultOrTaskOfResult(
        ResultTypeRecognizer recognizer,
        ITypeSymbol? type
    ) => recognizer.IsResultType(ResultTypeRecognizer.UnwrapTask(type));

    private static bool IsDiscarding(ITypeSymbol returnType) =>
        returnType.SpecialType == SpecialType.System_Void
        || returnType.ToDisplayString()
            is "System.Threading.Tasks.Task"
                or "System.Threading.Tasks.ValueTask";

    private static bool IsMapInvocation(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax invocation
    ) =>
        context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol
            is IMethodSymbol symbol
        && IsMapMethod(symbol);

    private static bool IsMapMethod(IMethodSymbol symbol)
    {
        string[] mapMethods =
        [
            "MapGet",
            "MapPost",
            "MapPut",
            "MapDelete",
            "MapPatch",
            "MapMethods",
        ];
        if (!mapMethods.Contains(symbol.Name))
        {
            return false;
        }

        // Either on IEndpointRouteBuilder or in EndpointRouteBuilderExtensions
        return symbol.ReceiverType?.Name == "IEndpointRouteBuilder"
            || symbol.ContainingType.Name.Contains("EndpointRouteBuilderExtensions")
            || (
                symbol.Parameters.Length > 0
                && symbol.Parameters[0].Type.Name == "IEndpointRouteBuilder"
            );
    }

    private static bool IsHttpResultType(ITypeSymbol type)
    {
        var fullName = type.ToDisplayString();
        // Already an EndpointResult or IResult
        if (
            fullName.Contains("LightningArc.Results.AspNetCore.EndpointResult")
            || fullName.Contains("Microsoft.AspNetCore.Http.IResult")
        )
        {
            return true;
        }

        if (
            type.AllInterfaces.Any(i =>
                i.ToDisplayString().Contains("Microsoft.AspNetCore.Http.IResult")
            )
        )
        {
            return true;
        }

        return type.BaseType != null && IsHttpResultType(type.BaseType);
    }
}
