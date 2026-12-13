using System.Linq;
using System.Threading;
using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using LightningArc.Results;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class ErrorAccumulationInLoopTests
{
    private const string Usings = """
        #nullable enable
        using System.Collections.Generic;
        using LightningArc.Results;
        """;

    [Test]
    public async Task ErrorPlusEquals_InsideForeach_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    foreach (var e in es) { [|errors += e|]; }
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task ErrorPlusEquals_InsideFor_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    for (int i = 0; i < es.Count; i++) { [|errors += es[i]|]; }
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task ErrorPlusEquals_InsideWhile_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    while (es.Count > 0) { [|errors += es[0]|]; }
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task ErrorPlusEquals_InsideDo_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    do { [|errors += es[0]|]; } while (false);
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task ErrorPlusEquals_OutsideAnyLoop_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(Error e)
                {
                    Error? errors = null;
                    errors += e;
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task IntPlusEquals_InsideLoop_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(int[] xs)
                {
                    int total = 0;
                    foreach (var i in xs) { total += i; }
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task StringPlusEquals_InsideLoop_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(string[] xs)
                {
                    string s = "";
                    foreach (var x in xs) { s += x; }
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task ErrorPlusEquals_InMethodCalledFromLoop_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                Error? _errors;

                void M(List<Error> es)
                {
                    foreach (var e in es) { Add(e); }
                }

                void Add(Error e)
                {
                    _errors += e;
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task ErrorPlusEquals_InsideLocalFunction_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                Error? _errors;

                void M(List<Error> es)
                {
                    foreach (var e in es)
                    {
                        void Local() { _errors += e; }
                        Local();
                    }
                }
            }
            """;

        await AnalyzerVerifier<ErrorAccumulationInLoopAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Foreach_Accumulation_CodeFix_Should_Collect_And_Aggregate_Once()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    foreach (var e in es) { [|errors += e|]; }
                    if (errors is not null) { throw new System.InvalidOperationException(errors.Message); }
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    var errorsList = new List<Error>();
                    foreach (var e in es) { errorsList.Add(e); }
                    errors = Error.Aggregate(errorsList);
                    if (errors is not null) { throw new System.InvalidOperationException(errors.Message); }
                }
            }
            """;

        await CodeFixVerifier<
            ErrorAccumulationInLoopAnalyzer,
            ErrorAccumulationInLoopCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task CodeFix_Avoids_The_Name_Of_An_Unused_Parameter()
    {
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es, int errorsList)
                {
                    Error? errors = null;
                    foreach (var e in es) { [|errors += e|]; }
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es, int errorsList)
                {
                    Error? errors = null;
                    var errorsList2 = new List<Error>();
                    foreach (var e in es) { errorsList2.Add(e); }
                    errors = Error.Aggregate(errorsList2);
                }
            }
            """;

        await CodeFixVerifier<
            ErrorAccumulationInLoopAnalyzer,
            ErrorAccumulationInLoopCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task For_Accumulation_Without_Collections_Using_CodeFix_Should_Add_Using()
    {
        const string code = """
            #nullable enable
            using LightningArc.Results;

            class C
            {
                void M(System.Collections.Generic.List<Error> es)
                {
                    Error? errors = null;
                    for (int i = 0; i < es.Count; i++) { [|errors += es[i]|]; }
                    if (errors is not null) { throw new System.InvalidOperationException(errors.Message); }
                }
            }
            """;

        const string fixedCode = """
            #nullable enable
            using LightningArc.Results;
            using System.Collections.Generic;

            class C
            {
                void M(System.Collections.Generic.List<Error> es)
                {
                    Error? errors = null;
                    var errorsList = new List<Error>();
                    for (int i = 0; i < es.Count; i++) { errorsList.Add(es[i]); }
                    errors = Error.Aggregate(errorsList);
                    if (errors is not null) { throw new System.InvalidOperationException(errors.Message); }
                }
            }
            """;

        await CodeFixVerifier<
            ErrorAccumulationInLoopAnalyzer,
            ErrorAccumulationInLoopCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task While_Loop_That_May_Run_Zero_Times_CodeFix_Should_Keep_Unconditional_Aggregate()
    {
        // Zero-iteration semantics pin: `Error.Aggregate` returns null for an
        // empty list (see ErrorTests / Error.Aggregate contract), so the
        // unconditional `errors = Error.Aggregate(errorsList);` preserves the
        // accumulator's null value when the loop body never runs. No
        // count-guard is needed, and none must appear.
        const string code = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    int i = 0;
                    while (i < es.Count) { [|errors += es[i++]|]; }
                    if (errors is not null) { throw new System.InvalidOperationException(errors.Message); }
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    int i = 0;
                    var errorsList = new List<Error>();
                    while (i < es.Count) { errorsList.Add(es[i++]); }
                    errors = Error.Aggregate(errorsList);
                    if (errors is not null) { throw new System.InvalidOperationException(errors.Message); }
                }
            }
            """;

        await CodeFixVerifier<
            ErrorAccumulationInLoopAnalyzer,
            ErrorAccumulationInLoopCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Aggregate_Empty_List_Returns_Null_Preserving_Zero_Iteration_Semantics()
    {
        // Runtime half of the zero-iteration pin above: the unconditional
        // assignment the fix emits is semantics-preserving only because
        // `Error.Aggregate` maps an empty list back to null.
        await Assert.That(Error.Aggregate([])).IsNull();    }

    [Test]
    public async Task CodeFix_With_Field_Accumulator_Offers_No_Fix()
    {
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using LightningArc.Results;

            class C
            {
                Error? _errors;

                void M(List<Error> es)
                {
                    foreach (var e in es) { _errors += e; }
                }
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task CodeFix_With_Read_Before_Loop_Offers_No_Fix()
    {
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using LightningArc.Results;

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    System.Console.WriteLine(errors is null);
                    foreach (var e in es) { errors += e; }
                    System.Console.WriteLine(errors is null);
                }
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task CodeFix_With_Read_Inside_Loop_Offers_No_Fix()
    {
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using LightningArc.Results;

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    foreach (var e in es)
                    {
                        errors += e;
                        System.Console.WriteLine(errors is null);
                    }
                    System.Console.WriteLine(errors is null);
                }
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task CodeFix_With_Second_Loop_Accumulation_Offers_No_Fix()
    {
        // A second loop's `+=` is an outside write the rewrite cannot absorb,
        // so the provider must decline even though each loop alone is fine.
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using LightningArc.Results;

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    foreach (var e in es) { errors += e; }
                    foreach (var e in es) { errors += e; }
                    System.Console.WriteLine(errors is null);
                }
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Initializer_Is_Not_Null() =>
        await AssertNotOfferedAsync(
            """
            Error? errors = Error.Validation.MissingField("x");
            foreach (var e in es) { errors += e; }
            """
        );

    [Test]
    public async Task Fix_Not_Offered_For_NonNullable_Accumulator() =>
        await AssertNotOfferedAsync(
            """
            Error errors = null!;
            foreach (var e in es) { errors += e; }
            """
        );

    // Only a derived type with its own "+" can be accumulated with "+=" at all.
    [Test]
    public async Task Fix_Not_Offered_For_Derived_Error_Accumulator()
    {
        IReadOnlyList<string> keys = await ProbeAsync(
            $$"""
            {{Usings}}

            class MyError : Error
            {
                private MyError() : base(1, 1, "x") {}

                public static MyError operator +(MyError? left, Error? right) => new();
            }

            class C
            {
                void M(List<Error> es)
                {
                    MyError? errors = null;
                    foreach (var e in es) { errors += e; }
                }
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Fix_Not_Offered_When_Accumulator_Outlives_An_Outer_Loop() =>
        await AssertNotOfferedAsync(
            """
            Error? errors = null;
            for (int i = 0; i < 2; i++)
            {
                foreach (var e in es) { errors += e; }
            }
            """
        );

    [Test]
    public async Task Fix_Not_Offered_When_Accumulator_Is_Captured_By_A_Lambda() =>
        await AssertNotOfferedAsync(
            """
            Error? errors = null;
            System.Action collect = () =>
            {
                foreach (var e in es) { errors += e; }
            };
            collect();
            collect();
            """
        );

    [Test]
    public async Task Fix_Not_Offered_When_Accumulator_Is_Captured_By_A_Local_Function() =>
        await AssertNotOfferedAsync(
            """
            Error? errors = null;
            void Collect()
            {
                foreach (var e in es) { errors += e; }
            }
            Collect();
            Collect();
            """
        );

    [Test]
    [Arguments(" = null")]
    [Arguments(" = default")]
    [Arguments(" = default(Error)")]
    public async Task Fix_Offered_For_Empty_Initializer(string initializer)
    {
        IReadOnlyList<string> keys = await GetOfferedKeysAsync(
            $$"""
            Error? errors{{initializer}};
            foreach (var e in es) { errors += e; }
            """
        );

        await Assert.That(keys.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Fix_Offered_When_Accumulator_Is_Declared_Inside_The_Outer_Loop()
    {
        IReadOnlyList<string> keys = await GetOfferedKeysAsync(
            """
            for (int i = 0; i < 2; i++)
            {
                Error? errors = null;
                foreach (var e in es) { errors += e; }
            }
            """
        );

        await Assert.That(keys.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Another_List_Type_Is_Visible()
    {
        const string source = """
            #nullable enable
            using LightningArc.Results;

            class List<T> { }

            class C
            {
                void M(Error[] es)
                {
                    Error? errors = null;
                    foreach (var e in es) { errors += e; }
                }
            }
            """;

        await Assert.That((await ProbeAsync(source)).Count).IsEqualTo(0);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Collections_Using_Is_Scoped_To_Another_Namespace()
    {
        const string source = """
            #nullable enable
            using LightningArc.Results;

            namespace A
            {
                using System.Collections.Generic;
            }

            namespace B
            {
                class C
                {
                    void M(Error[] es)
                    {
                        Error? errors = null;
                        foreach (var e in es) { errors += e; }
                    }
                }
            }
            """;

        await Assert.That((await ProbeAsync(source)).Count).IsEqualTo(0);
    }

    [Test]
    public async Task Fix_Does_Not_Add_Using_When_Global_Using_Exists()
    {
        const string code = """
            #nullable enable
            using LightningArc.Results;

            class C
            {
                void M(Error[] es)
                {
                    Error? errors = null;
                    foreach (var e in es) { [|errors += e|]; }
                }
            }
            """;

        const string fixedCode = """
            #nullable enable
            using LightningArc.Results;

            class C
            {
                void M(Error[] es)
                {
                    Error? errors = null;
                    var errorsList = new List<Error>();
                    foreach (var e in es) { errorsList.Add(e); }
                    errors = Error.Aggregate(errorsList);
                }
            }
            """;

        const string globalUsings = "global using System.Collections.Generic;";

        await CodeFixVerifier<
            ErrorAccumulationInLoopAnalyzer,
            ErrorAccumulationInLoopCodeFixProvider
        >.VerifyCodeFixAsync([code, globalUsings], [fixedCode, globalUsings]);
    }

    [Test]
    [Arguments("finally { System.Console.WriteLine(errors); }")]
    [Arguments("catch { System.Console.WriteLine(errors); }")]
    [Arguments("catch when (errors is null) { }")]
    public async Task Fix_Not_Offered_When_Handler_Of_Enclosing_Try_Reads_Accumulator(
        string handler
    ) =>
        await AssertNotOfferedAsync(
            $$"""
            Error? errors = null;
            try
            {
                foreach (var e in es) { errors += e; }
            }
            {{handler}}
            """
        );

    [Test]
    public async Task Fix_Offered_When_Accumulator_Is_Only_Read_After_The_Loop_Inside_Try()
    {
        IReadOnlyList<string> keys = await GetOfferedKeysAsync(
            """
            try
            {
                Error? errors = null;
                foreach (var e in es) { errors += e; }
                System.Console.WriteLine(errors);
            }
            catch { }
            """
        );

        await Assert.That(keys.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("catch { }")]
    [Arguments("catch (System.Exception) { }")]
    [Arguments("finally { }")]
    public async Task Fix_Not_Offered_When_Accumulator_Outlives_A_Try_Around_The_Loop(
        string handler
    ) =>
        await AssertNotOfferedAsync(
            $$"""
            Error? errors = null;
            try
            {
                foreach (var e in es) { errors += e; }
            }
            {{handler}}
            System.Console.WriteLine(errors);
            """
        );

    [Test]
    public async Task Fix_Not_Offered_When_A_Local_Function_Reads_Accumulator_During_Loop() =>
        await AssertNotOfferedAsync(
            """
            Error? errors = null;
            foreach (var e in es) { errors += e; Log(); }
            void Log() => System.Console.WriteLine(errors);
            """
        );

    [Test]
    public async Task Fix_Not_Offered_When_A_Lambda_Refers_To_Accumulator() =>
        await AssertNotOfferedAsync(
            """
            Error? errors = null;
            System.Action log = null!;
            foreach (var e in es) { errors += e; log?.Invoke(); }
            log = () => System.Console.WriteLine(errors);
            """
        );

    [Test]
    public async Task Fix_Offered_When_Declaring_Local_Function_Reads_Accumulator()
    {
        IReadOnlyList<string> keys = await GetOfferedKeysAsync(
            """
            void Collect()
            {
                Error? errors = null;
                foreach (var e in es) { errors += e; }
                System.Console.WriteLine(errors);
            }
            Collect();
            """
        );

        await Assert.That(keys.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Scope_Contains_Goto() =>
        await AssertNotOfferedAsync(
            """
            int attempts = 0;
            Error? errors = null;
            retry:
            attempts++;
            foreach (var e in es) { errors += e; }
            if (attempts < 2) goto retry;
            """
        );

    private static Task<IReadOnlyList<string>> ProbeAsync(string source) =>
        CodeFixProbe.GetOfferedKeysAsync<
            ErrorAccumulationInLoopAnalyzer,
            ErrorAccumulationInLoopCodeFixProvider
        >(source);

    private static Task<IReadOnlyList<string>> GetOfferedKeysAsync(string body) =>
        ProbeAsync(
            $$"""
            {{Usings}}

            class C
            {
                void M(List<Error> es)
                {
                    {{body}}
                }
            }
            """
        );

    private static async Task AssertNotOfferedAsync(string body) =>
        await Assert.That((await GetOfferedKeysAsync(body)).Count).IsEqualTo(0);

    private static async Task<int> CountFixesOfferedAsync(string source)
    {
        // The diagnostic still fires, but the provider must decline when the
        // accumulator is not a loop-local rewrite candidate. Drive the provider
        // directly, since CodeFixVerifier cannot express "no fix offered".
        using AdhocWorkspace workspace = new();
        var project = workspace
            .AddProject("Guards", LanguageNames.CSharp)
            .AddMetadataReference(
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location)
            )
            .AddMetadataReference(
                MetadataReference.CreateFromFile(
                    typeof(System.Collections.Generic.List<>).Assembly.Location
                )
            )
            .AddMetadataReference(
                MetadataReference.CreateFromFile(
                    typeof(LightningArc.Results.Error).Assembly.Location
                )
            );
        Document document = project.AddDocument("Guard.cs", source);

        SyntaxTree? tree = await document.GetSyntaxTreeAsync(CancellationToken.None);
        await Assert.That(tree).IsNotNull();

        var root = await tree!.GetRootAsync(CancellationToken.None);
        var accumulation = root
            .DescendantNodes()
            .OfType<AssignmentExpressionSyntax>()
            .First(a =>
                a.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.AddAssignmentExpression)
            );

        Diagnostic diagnostic = Diagnostic.Create(
            ErrorAccumulationInLoopAnalyzer.Rule,
            Location.Create(tree, accumulation.Span)
        );

        int fixesOffered = 0;
        var context = new CodeFixContext(
            document,
            diagnostic,
            (action, diagnostics) => fixesOffered++,
            CancellationToken.None
        );

        await new ErrorAccumulationInLoopCodeFixProvider().RegisterCodeFixesAsync(context);

        return fixesOffered;
    }
}
