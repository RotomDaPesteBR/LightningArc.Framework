using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LightningArc.Analyzers;

/// <summary>
/// Recognizes the <c>LightningArc.Results.ResultExtensions</c> pipeline methods
/// (<c>Map</c>, <c>Bind</c>, <c>Tap</c>, …) and the types that flow through them.
/// </summary>
internal static class ResultPipelineMethods
{
    /// <summary>
    /// Whether <paramref name="method"/>, in either its reduced or static form, is the
    /// <c>LightningArc.Results.ResultExtensions</c> method called <paramref name="name"/>.
    /// </summary>
    public static bool IsPipelineMethod(IMethodSymbol method, string name)
    {
        IMethodSymbol definition = method.ReducedFrom ?? method;

        return definition.Name == name
            && definition.ContainingType is { Name: "ResultExtensions", ContainingType: null } type
            && type.ContainingNamespace.ToDisplayString() == "LightningArc.Results";
    }

    /// <summary>
    /// The method name and symbol of <paramref name="invocation"/> when it calls the
    /// <c>LightningArc.Results.ResultExtensions</c> method called one of
    /// <paramref name="names"/>; otherwise null. The name is checked before the symbol is bound.
    /// </summary>
    public static (SimpleNameSyntax Name, IMethodSymbol Method)? GetPipelineInvocation(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        CancellationToken cancellationToken,
        params string[] names
    )
    {
        SimpleNameSyntax? name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };

        return
            name != null
            && names.Contains(name.Identifier.ValueText)
            && model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method
            && IsPipelineMethod(method, name.Identifier.ValueText)
            ? (name, method)
            : null;
    }

    /// <summary>
    /// The <c>T</c> of a <c>Result&lt;T&gt;</c> return type, looking through <c>Task</c> and
    /// <c>ValueTask</c>; null for any other type, including the non-generic <c>Result</c>.
    /// </summary>
    public static ITypeSymbol? ResultValueType(
        ITypeSymbol? returnType,
        ResultTypeRecognizer recognizer
    ) =>
        ResultTypeRecognizer.UnwrapTask(returnType)
            is INamedTypeSymbol { Name: "Result", Arity: 1 } result
        && recognizer.IsResultType(result)
            ? result.TypeArguments[0]
            : null;

    /// <summary>
    /// Whether <paramref name="type"/> is <c>Task</c>, <c>Task&lt;T&gt;</c>, <c>ValueTask</c>
    /// or <c>ValueTask&lt;T&gt;</c>.
    /// </summary>
    public static bool IsAwaitable(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "Task" or "ValueTask", Arity: 0 or 1 } task
        && task.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";
}
