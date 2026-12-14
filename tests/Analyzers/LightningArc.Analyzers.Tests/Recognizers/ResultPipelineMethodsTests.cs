using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Recognizers;

/// <summary>
/// Pins the boundaries of <c>LightningArc.Analyzers.ResultPipelineMethods</c>, reached via
/// reflection because the type is internal to the analyzers assembly.
/// </summary>
[Category("Recognizers")]
public class ResultPipelineMethodsTests
{
    private static readonly Type HelperType = RecognizerTestCompilations.GetRecognizerType(
        "ResultPipelineMethods"
    );

    private const string ProbeSource = """
        using System.Threading.Tasks;
        using LightningArc.Results;
        using Other;

        namespace Other
        {
            public static class ResultExtensions
            {
                public static int Map(this int value) => value;
            }

            public class Result<T> { }
        }

        public class Probe
        {
            public Task<LightningArc.Results.Result<int>> TaskResultField = null!;
            public ValueTask<LightningArc.Results.Result<int>> ValueTaskResultField;
            public LightningArc.Results.Result<int> GenericResultField = null!;
            public LightningArc.Results.Result ResultField = null!;
            public Other.Result<int> ForeignResultField = null!;
            public Task TaskField = null!;
            public Task<int> GenericTaskField = null!;
            public ValueTask PlainValueTaskField;
            public ValueTask<int> ValueTaskField;
            public int IntField;

            public void Run(LightningArc.Results.Result<int> result, int number)
            {
                var mapped = result.Map(x => x + 1);
                var statically = LightningArc.Results.ResultExtensions.Map(result, x => x + 1);
                var foreign = number.Map();
            }
        }
        """;

    private static readonly CSharpCompilation Compilation = RecognizerTestCompilations.Create(
        ProbeSource
    );

    private static IMethodSymbol InvokedMethod(string variableName)
    {
        SyntaxTree tree = Compilation.SyntaxTrees.Single();
        var invocation = (InvocationExpressionSyntax)
            tree.GetRoot()
                .DescendantNodes()
                .OfType<VariableDeclaratorSyntax>()
                .Single(v => v.Identifier.ValueText == variableName)
                .Initializer!.Value;

        return (IMethodSymbol)Compilation.GetSemanticModel(tree).GetSymbolInfo(invocation).Symbol!;
    }

    private static ITypeSymbol? FieldType(string name) =>
        RecognizerTestCompilations.GetFieldType(Compilation, "Probe", name);

    private static object? Invoke(string method, params object?[] args) =>
        HelperType.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);

    private static object? ResultValueType(string fieldName) =>
        Invoke(
            "ResultValueType",
            FieldType(fieldName),
            RecognizerTestCompilations.Resolve(
                RecognizerTestCompilations.GetRecognizerType("ResultTypeRecognizer"),
                Compilation
            )
        );

    [Test]
    [Arguments("mapped")]
    [Arguments("statically")]
    public async Task IsPipelineMethod_ResultExtensions_Map_True(string variableName)
    {
        await Assert
            .That((bool)Invoke("IsPipelineMethod", InvokedMethod(variableName), "Map")!)
            .IsTrue();
    }

    [Test]
    public async Task IsPipelineMethod_Other_Name_False()
    {
        await Assert
            .That((bool)Invoke("IsPipelineMethod", InvokedMethod("mapped"), "Bind")!)
            .IsFalse();
    }

    [Test]
    public async Task IsPipelineMethod_Foreign_Namespace_Map_False()
    {
        await Assert
            .That((bool)Invoke("IsPipelineMethod", InvokedMethod("foreign"), "Map")!)
            .IsFalse();
    }

    [Test]
    [Arguments("TaskResultField")]
    [Arguments("ValueTaskResultField")]
    [Arguments("GenericResultField")]
    public async Task ResultValueType_Of_Generic_Result_Is_Value_Type(string fieldName)
    {
        var value = (ITypeSymbol?)ResultValueType(fieldName);

        await Assert.That(value?.SpecialType).IsEqualTo(SpecialType.System_Int32);
    }

    [Test]
    [Arguments("ResultField")]
    [Arguments("ForeignResultField")]
    [Arguments("GenericTaskField")]
    [Arguments("IntField")]
    public async Task ResultValueType_Without_Generic_Result_Is_Null(string fieldName)
    {
        await Assert.That(ResultValueType(fieldName)).IsNull();
    }

    [Test]
    [Arguments("TaskField")]
    [Arguments("GenericTaskField")]
    [Arguments("PlainValueTaskField")]
    [Arguments("ValueTaskField")]
    public async Task IsAwaitable_Task_Types_True(string fieldName)
    {
        await Assert.That((bool)Invoke("IsAwaitable", FieldType(fieldName))!).IsTrue();
    }

    [Test]
    [Arguments("IntField")]
    [Arguments("GenericResultField")]
    public async Task IsAwaitable_Other_Types_False(string fieldName)
    {
        await Assert.That((bool)Invoke("IsAwaitable", FieldType(fieldName))!).IsFalse();
    }

    [Test]
    public async Task Probe_Compiles()
    {
        await Assert
            .That(Compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
            .IsEmpty();
    }
}
