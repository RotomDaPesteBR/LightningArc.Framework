using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using VerifyAn = LightningArc.Analyzers.Tests.Verifiers.AnalyzerVerifier<LightningArc.Analyzers.AsyncDelegateInSyncStepAnalyzer>;
using VerifyFix = LightningArc.Analyzers.Tests.Verifiers.CodeFixVerifier<
    LightningArc.Analyzers.AsyncDelegateInSyncStepAnalyzer,
    LightningArc.Analyzers.CodeFixes.AsyncDelegateInSyncStepCodeFixProvider>;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class AsyncDelegateInSyncStepTests
{
    private const string _usings = """
        using LightningArc.Results;
        using System;
        using System.Threading.Tasks;

        """;

    private static string InClass(string members) =>
        _usings
        + $$"""
            class C
            {
                static Task<int> GetAsync(int v) => Task.FromResult(v);
                static Task LogAsync(int v) => Task.CompletedTask;

                {{members}}
            }
            """;

    private static string InMethod(string body) =>
        InClass(
            $$"""
            void M(Result<int> r)
                {
                    {{body}}
                }
            """
        );

    private static string InAsyncMethod(string body) =>
        InClass(
            $$"""
            async Task M(Result<int> r)
                {
                    await Task.Yield();
                    {{body}}
                }
            """
        );

    private static async Task AssertNoFix(string source)
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            AsyncDelegateInSyncStepAnalyzer,
            AsyncDelegateInSyncStepCodeFixProvider
        >(source);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Map_With_Async_Lambda_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InMethod("var x = r.[|Map|](async v => await GetAsync(v));")
        );

    [Test]
    public async Task Map_With_Task_Returning_Lambda_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(InMethod("var x = r.[|Map|](v => GetAsync(v));"));

    [Test]
    public async Task Map_With_Task_Returning_Method_Group_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(InMethod("var x = r.[|Map|](GetAsync);"));

    [Test]
    public async Task Async_Lambda_In_Tap_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InMethod("r.[|Tap|](async v => await LogAsync(v));")
        );

    [Test]
    public async Task Async_Anonymous_Method_In_Tap_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InMethod("r.[|Tap|](async delegate(int v) { await LogAsync(v); });")
        );

    [Test]
    public async Task Task_Returning_Lambda_In_OnFailure_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(InMethod("r.[|OnFailure|](e => LogAsync(0));"));

    [Test]
    public async Task Static_Call_Reports_On_Method_Name() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InMethod("ResultExtensions.[|Tap|](r, v => LogAsync(v));")
        );

    [Test]
    public async Task Sync_Tap_Not_Reported() =>
        await VerifyAn.VerifyAnalyzerAsync(InMethod("r.Tap(v => Console.WriteLine(v));"));

    [Test]
    public async Task Sync_Map_Not_Reported() =>
        await VerifyAn.VerifyAnalyzerAsync(InMethod("var x = r.Map(v => v + 1);"));

    [Test]
    public async Task Explicitly_Discarded_Task_Not_Reported() =>
        await VerifyAn.VerifyAnalyzerAsync(InMethod("r.Tap(v => _ = LogAsync(v));"));

    [Test]
    public async Task User_Tap_Extension_Not_Reported() =>
        await VerifyAn.VerifyAnalyzerAsync(
            """
            using System;
            using System.Threading.Tasks;
            using LightningArc.Results;

            namespace Other
            {
                static class E
                {
                    public static void Tap(this Result<int> r, Action<int> a) { }
                }

                class C
                {
                    void M()
                    {
                        Result<int> r = default!;
                        E.Tap(r, async v => await Task.Delay(v));
                    }
                }
            }
            """
        );

    [Test]
    public async Task Fix_Map_In_Async_Method() =>
        await VerifyFix.VerifyCodeFixAsync(
            InClass(
                """
                async Task<Result<int>> M(Result<int> r)
                    {
                        var x = r.[|Map|](v => GetAsync(v));
                        return {|CS0029:x|};
                    }
                """
            ),
            InClass(
                """
                async Task<Result<int>> M(Result<int> r)
                    {
                        var x = await r.MapAsync(v => GetAsync(v));
                        return x;
                    }
                """
            )
        );

    [Test]
    public async Task Fix_Tap_In_Async_Method() =>
        await VerifyFix.VerifyCodeFixAsync(
            InAsyncMethod("r.[|Tap|](async v => await LogAsync(v));"),
            InAsyncMethod("await r.TapAsync(async v => await LogAsync(v));")
        );

    [Test]
    public async Task Fix_Parenthesizes_A_Receiver() =>
        await VerifyFix.VerifyCodeFixAsync(
            InAsyncMethod("var x = r.[|Map|](v => GetAsync(v)).Value;"),
            InAsyncMethod("var x = (await r.MapAsync(v => GetAsync(v))).Value;")
        );

    [Test]
    public async Task Fix_Preserves_Trivia() =>
        await VerifyFix.VerifyCodeFixAsync(
            InAsyncMethod("var x = /* a */ r.[|Map|] /* b */ (v => GetAsync(v));"),
            InAsyncMethod("var x = /* a */ await r.MapAsync /* b */ (v => GetAsync(v));")
        );

    // The innermost function decides whether 'await' is allowed.
    [Test]
    public async Task Fix_In_Async_Lambda_Inside_Sync_Method() =>
        await VerifyFix.VerifyCodeFixAsync(
            InMethod("Func<Task> f = async () => r.[|Tap|](v => LogAsync(v));"),
            InMethod("Func<Task> f = async () => await r.TapAsync(v => LogAsync(v));")
        );

    [Test]
    public async Task Fix_Return_In_NonAsync_Task_Method() =>
        await VerifyFix.VerifyCodeFixAsync(
            InClass(
                "Task<Result<int>> M(Result<int> r) => {|CS0029:r.[|Map|](v => GetAsync(v))|};"
            ),
            InClass("Task<Result<int>> M(Result<int> r) => r.MapAsync(v => GetAsync(v));")
        );

    [Test]
    public async Task Fix_Return_Statement_In_NonAsync_Task_Method() =>
        await VerifyFix.VerifyCodeFixAsync(
            InClass(
                """
                Task<Result<int>> M(Result<int> r)
                    {
                        return {|CS0029:r.[|Map|](v => GetAsync(v))|};
                    }
                """
            ),
            InClass(
                """
                Task<Result<int>> M(Result<int> r)
                    {
                        return r.MapAsync(v => GetAsync(v));
                    }
                """
            )
        );

    // The lambda takes its Task return type from the delegate it is assigned to.
    [Test]
    public async Task Fix_Return_In_NonAsync_Lambda() =>
        await VerifyFix.VerifyCodeFixAsync(
            InMethod(
                "Func<Result<int>, Task<Result<int>>> f = x => {|CS0029:{|CS1662:x.[|Map|](v => GetAsync(v))|}|};"
            ),
            InMethod(
                "Func<Result<int>, Task<Result<int>>> f = x => x.MapAsync(v => GetAsync(v));"
            )
        );

    // The examples of docs/analyzers/LARC016.md.
    [Test]
    public async Task Fix_Documented_Examples() =>
        await VerifyFix.VerifyCodeFixAsync(
            InClass(
                """
                static Task LogErrorAsync(Error error) => Task.CompletedTask;

                    async Task M(Result<int> user)
                    {
                        var profile = user.[|Map|](id => GetAsync(id));
                        user.[|Tap|](async id => await LogAsync(id));
                        user.[|OnFailure|](error => LogErrorAsync(error));
                    }
                """
            ),
            InClass(
                """
                static Task LogErrorAsync(Error error) => Task.CompletedTask;

                    async Task M(Result<int> user)
                    {
                        var profile = await user.MapAsync(id => GetAsync(id));
                        await user.TapAsync(async id => await LogAsync(id));
                        await user.OnFailureAsync(error => LogErrorAsync(error));
                    }
                """
            )
        );

    [Test]
    public async Task Fix_Withheld_When_Downstream_Breaks() =>
        await AssertNoFix(
            InAsyncMethod(
                """
                var x = r.[|Map|](v => GetAsync(v));
                        Task<int> t = x.Value;
                """
            )
        );

    [Test]
    public async Task Fix_Withheld_In_NonAsync_Void_Method() =>
        await AssertNoFix(InMethod("r.[|Tap|](async v => await LogAsync(v));"));

    [Test]
    public async Task Fix_Withheld_In_Sync_Lambda_Inside_Async_Method() =>
        await AssertNoFix(
            InAsyncMethod("Action a = () => r.[|Tap|](v => LogAsync(v));")
        );

    [Test]
    public async Task Fix_Withheld_In_Conditional_Access() =>
        await AssertNoFix(InAsyncMethod("var x = r?.[|Map|](v => GetAsync(v));"));

    [Test]
    public async Task Fix_Withheld_Inside_Lock() =>
        await AssertNoFix(
            InAsyncMethod("lock (this) { r.[|Tap|](v => LogAsync(v)); }")
        );

    // Task<Result<int>> does not convert to ValueTask<Result<int>>.
    [Test]
    public async Task Fix_Withheld_When_Renamed_Call_Does_Not_Match_The_Return_Type()
    {
        string source = InClass(
            "ValueTask<Result<int>> M(Result<int> r) => {|CS0029:r.[|Map|](v => GetAsync(v))|};"
        );

        await VerifyFix.VerifyCodeFixAsync(source, source);
    }

    // Already awaited: a second 'await' would not compile.
    [Test]
    public async Task Fix_Withheld_When_Already_Awaited()
    {
        string source = InAsyncMethod("{|CS1061:await r.[|Tap|](v => LogAsync(v))|};");

        await VerifyFix.VerifyCodeFixAsync(source, source);
    }
}
