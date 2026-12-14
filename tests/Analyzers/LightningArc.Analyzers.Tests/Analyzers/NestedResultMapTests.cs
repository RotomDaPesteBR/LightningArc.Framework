using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using VerifyAn = LightningArc.Analyzers.Tests.Verifiers.AnalyzerVerifier<LightningArc.Analyzers.NestedResultMapAnalyzer>;
using VerifyFix = LightningArc.Analyzers.Tests.Verifiers.CodeFixVerifier<
    LightningArc.Analyzers.NestedResultMapAnalyzer,
    LightningArc.Analyzers.CodeFixes.NestedResultMapCodeFixProvider>;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class NestedResultMapTests
{
    private const string _usings = """
        using LightningArc.Results;
        using System.Threading.Tasks;

        """;

    private static string InMethod(string body) =>
        _usings
        + $$"""
            class C
            {
                void M()
                {
                    Result<int> r = default!;
                    {{body}}
                }
            }
            """;

    private static string InAsyncMethod(string body) =>
        _usings
        + $$"""
            class C
            {
                async Task M()
                {
                    Task<Result<int>> t = default!;
                    {{body}}
                }
            }
            """;

    private static async Task AssertNoFix(string source)
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            NestedResultMapAnalyzer,
            NestedResultMapCodeFixProvider
        >(source);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Map_Returning_Generic_Result_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InMethod("var x = r.[|Map|](v => Result.Success(v + 1));")
        );

    [Test]
    public async Task MapAsync_On_Task_Returning_Result_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InAsyncMethod("var x = await t.[|MapAsync|](v => Result.Success(v));")
        );

    [Test]
    public async Task Static_Call_Reports_On_Method_Name() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InMethod("var x = ResultExtensions.[|Map|](r, v => Result.Success(v));")
        );

    [Test]
    public async Task Map_Returning_Plain_Value_Not_Reported() =>
        await VerifyAn.VerifyAnalyzerAsync(InMethod("var x = r.Map(v => v + 1);"));

    [Test]
    public async Task User_Map_Extension_Not_Reported() =>
        await VerifyAn.VerifyAnalyzerAsync(
            """
            using System;
            using LightningArc.Results;

            namespace Other
            {
                static class E
                {
                    public static Result<Result<int>> Map(this Result<int> r, Func<int, Result<int>> f) => default!;
                }

                class C
                {
                    void M()
                    {
                        Result<int> r = default!;
                        var x = E.Map(r, v => Result.Success(v));
                    }
                }
            }
            """
        );

    [Test]
    public async Task Fix_Renames_To_Bind() =>
        await VerifyFix.VerifyCodeFixAsync(
            InMethod("var x = r.[|Map|](v => Result.Success(v + 1));"),
            InMethod("var x = r.Bind(v => Result.Success(v + 1));")
        );

    [Test]
    public async Task Fix_Renames_To_Bind_When_Target_Is_The_Inner_Result() =>
        await VerifyFix.VerifyCodeFixAsync(
            InMethod("Result<int> x = {|CS0266:r.[|Map|](v => Result.Success(v + 1))|};"),
            InMethod("Result<int> x = r.Bind(v => Result.Success(v + 1));")
        );

    [Test]
    public async Task Fix_Renames_To_BindAsync() =>
        await VerifyFix.VerifyCodeFixAsync(
            InAsyncMethod("var x = await t.[|MapAsync|](v => Result.Success(v));"),
            InAsyncMethod("var x = await t.BindAsync(v => Result.Success(v));")
        );

    [Test]
    public async Task Fix_Preserves_Trivia() =>
        await VerifyFix.VerifyCodeFixAsync(
            InMethod(
                """
                var x = r
                            // chained
                            . /* a */ [|Map|] /* b */ (v => Result.Success(v));
                """
            ),
            InMethod(
                """
                var x = r
                            // chained
                            . /* a */ Bind /* b */ (v => Result.Success(v));
                """
            )
        );

    [Test]
    public async Task Fix_Withheld_When_No_Bind_Overload() =>
        await AssertNoFix(InMethod("var x = r.[|Map|](v => Result.Success());"));

    // Bind<int, Result<int>> compiles, by wrapping the lambda's result once more.
    [Test]
    public async Task Fix_Withheld_With_Explicit_Type_Arguments() =>
        await AssertNoFix(
            InMethod("var x = r.[|Map|]<int, Result<int>>(v => Result.Success(v));")
        );

    // Result<int> converts implicitly back to Result<Result<int>>, keeping the nesting.
    [Test]
    public async Task Fix_Withheld_When_Target_Type_Rewraps_The_Result() =>
        await AssertNoFix(
            InMethod("Result<Result<int>> x = r.[|Map|](v => Result.Success(v));")
        );

    [Test]
    public async Task Fix_Withheld_When_Awaited_Value_Is_Rewrapped() =>
        await AssertNoFix(
            InAsyncMethod(
                "Result<Result<int>> x = await t.[|MapAsync|](v => Result.Success(v)).ConfigureAwait(false);"
            )
        );

    [Test]
    public async Task Fix_Withheld_When_Downstream_Breaks() =>
        await AssertNoFix(
            InMethod(
                """
                var x = r.[|Map|](v => Result.Success(v));
                        if (x.IsSuccess) { var inner = x.Value.IsSuccess; }
                """
            )
        );
}
