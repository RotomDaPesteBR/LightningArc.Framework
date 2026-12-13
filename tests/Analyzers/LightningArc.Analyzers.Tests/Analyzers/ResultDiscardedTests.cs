using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using Microsoft.CodeAnalysis.CodeFixes;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class ResultDiscardedTests
{
    private const string Usings = """
        using LightningArc.Results;
        """;

    [Test]
    public async Task Discarded_Result_Invocation_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result DoWork() => Result.Success();

                void Main()
                {
                    [|DoWork()|];
                }
            }
            """;

        await AnalyzerVerifier<ResultDiscardedAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Assigned_Result_Invocation_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result DoWork() => Result.Success();

                void Main()
                {
                    var result = DoWork();
                }
            }
            """;

        await AnalyzerVerifier<ResultDiscardedAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Result_In_If_Condition_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result DoWork() => Result.Success();

                void Main()
                {
                    if (DoWork().IsSuccess) { }
                }
            }
            """;

        await AnalyzerVerifier<ResultDiscardedAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Discarded_SearchResult_Invocation_NoDiagnostic()
    {
        // Regression pin (renumbering fix): LARC003 used a .Contains("Result")
        // substring match and false-matched any consumer type with "Result" in
        // its name. Symbol equality must reject this; reverting reports and fails.
        const string code = $$"""
            {{Usings}}

            class SearchResult
            {
            }

            class Program
            {
                SearchResult DoWork() => new SearchResult();

                void Main()
                {
                    DoWork();
                }
            }
            """;

        await AnalyzerVerifier<ResultDiscardedAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Discarded_ApiResult_Invocation_NoDiagnostic()
    {
        // Regression pin (renumbering fix): same substring trap as SearchResult
        // above, with a second representative consumer-type name.
        const string code = $$"""
            {{Usings}}

            class ApiResult
            {
            }

            class Program
            {
                ApiResult DoWork() => new ApiResult();

                void Main()
                {
                    DoWork();
                }
            }
            """;

        await AnalyzerVerifier<ResultDiscardedAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Discarded_Result_CodeFix_Should_Assign_Discard()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result DoWork() => Result.Success();

                void Main()
                {
                    [|DoWork()|];
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                Result DoWork() => Result.Success();

                void Main()
                {
                    _ = DoWork();
                }
            }
            """;

        await CodeFixVerifier<
            ResultDiscardedAnalyzer,
            ResultDiscardedCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Discarded_Result_FixAll_Should_Fix_Both_Occurrences()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result DoWork() => Result.Success();

                void Main()
                {
                    [|DoWork()|];
                    [|DoWork()|];
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                Result DoWork() => Result.Success();

                void Main()
                {
                    _ = DoWork();
                    _ = DoWork();
                }
            }
            """;

        await CodeFixVerifier<
            ResultDiscardedAnalyzer,
            ResultDiscardedCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    private static string Fixture(string members) =>
        $$"""
        using System;
        using System.Threading.Tasks;
        using LightningArc.Results;

        class Program
        {
            Result Do() => Result.Success();

            Task<Result> DoAsync() => Task.FromResult(Result.Success());

        {{members}}
        }
        """;

    private static Task VerifyPropagateAsync(
        string source,
        string fixedSource,
        bool wrap = true
    ) =>
        CodeFixVerifier<
            ResultDiscardedAnalyzer,
            ResultDiscardedCodeFixProvider
        >.VerifyCodeFixAsync(
            wrap ? Fixture(source) : source,
            wrap ? Fixture(fixedSource) : fixedSource,
            ResultDiscardedCodeFixProvider.PropagateKey
        );

    private static async Task AssertOnlyDiscardOfferedAsync(string source)
    {
        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultDiscardedAnalyzer,
            ResultDiscardedCodeFixProvider
        >(source);

        await Assert
            .That(string.Join(",", keys))
            .IsEqualTo(nameof(ResultDiscardedCodeFixProvider));
    }

    private const string SyncSource = """
            Result M()
            {
                [|Do()|];
                return Result.Success();
            }
        """;

    private const string SyncFixed = """
            Result M()
            {
                var result = Do();
                if (result.IsFailure)
                    return result.Error;
                return Result.Success();
            }
        """;

    [Test]
    public async Task Awaited_Result_Discard_Reports()
    {
        await AnalyzerVerifier<ResultDiscardedAnalyzer>.VerifyAnalyzerAsync(
            Fixture("    async Task M() { [|await DoAsync()|]; }")
        );
    }

    [Test]
    public async Task Awaited_Non_Result_Should_Not_Report_Diagnostic()
    {
        await AnalyzerVerifier<ResultDiscardedAnalyzer>.VerifyAnalyzerAsync(
            Fixture("    async Task M() { await Task.Delay(1); _ = await DoAsync(); }")
        );
    }

    [Test]
    public async Task Awaited_Discard_Fix()
    {
        await CodeFixVerifier<
            ResultDiscardedAnalyzer,
            ResultDiscardedCodeFixProvider
        >.VerifyCodeFixAsync(
            Fixture("    async Task M() { [|await DoAsync()|]; }"),
            Fixture("    async Task M() { _ = await DoAsync(); }"),
            nameof(ResultDiscardedCodeFixProvider)
        );
    }

    [Test]
    public async Task Propagate_Is_Offered_Before_Discard()
    {
        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultDiscardedAnalyzer,
            ResultDiscardedCodeFixProvider
        >(Fixture(SyncSource));

        await Assert
            .That(string.Join(",", keys))
            .IsEqualTo("LARC003.Propagate,ResultDiscardedCodeFixProvider");
    }

    [Test]
    public async Task Propagate_Sync() => await VerifyPropagateAsync(SyncSource, SyncFixed);

    [Test]
    public async Task Propagate_Async() =>
        await VerifyPropagateAsync(
            """
                async Task<Result> M()
                {
                    [|await DoAsync()|];
                    return Result.Success();
                }
            """,
            """
                async Task<Result> M()
                {
                    var result = await DoAsync();
                    if (result.IsFailure)
                        return result.Error;
                    return Result.Success();
                }
            """
        );

    [Test]
    public async Task Propagate_Conditional_Access_Await() =>
        await VerifyPropagateAsync(
            """
                async Task<Result> M(Program other)
                {
                    [|await other?.DoAsync()|];
                    return Result.Success();
                }
            """,
            """
                async Task<Result> M(Program other)
                {
                    var result = await other?.DoAsync();
                    if (result.IsFailure)
                        return result.Error;
                    return Result.Success();
                }
            """
        );

    [Test]
    public async Task Propagate_Unique_Name() =>
        await VerifyPropagateAsync(
            """
                Result M()
                {
                    var result = 1;
                    result++;
                    [|Do()|];
                    return Result.Success();
                }
            """,
            """
                Result M()
                {
                    var result = 1;
                    result++;
                    var result2 = Do();
                    if (result2.IsFailure)
                        return result2.Error;
                    return Result.Success();
                }
            """
        );

    [Test]
    public async Task Propagate_Keeps_Comments() =>
        await VerifyPropagateAsync(
            """
                Result M()
                {
                    // before
                    [|Do()|]; // after
                    return Result.Success();
                }
            """,
            """
                Result M()
                {
                    // before
                    var result = Do(); // after
                    if (result.IsFailure)
                        return result.Error;
                    return Result.Success();
                }
            """
        );

    [Test]
    public async Task Propagate_Inside_Lambda_Uses_Lambda_Return_Type() =>
        await VerifyPropagateAsync(
            """
                void M()
                {
                    Func<Result> f = () =>
                    {
                        [|Do()|];
                        return Result.Success();
                    };
                }
            """,
            """
                void M()
                {
                    Func<Result> f = () =>
                    {
                        var result = Do();
                        if (result.IsFailure)
                            return result.Error;
                        return Result.Success();
                    };
                }
            """
        );

    [Test]
    public async Task Propagate_Inside_Inferred_Lambda_Compiles() =>
        await VerifyPropagateAsync(
            """
                void M()
                {
                    var f = () =>
                    {
                        [|Do()|];
                        return Result.Success();
                    };
                    var g = Task.Run(async () =>
                    {
                        _ = await DoAsync();
                        return Result<int>.Success(1);
                    });
                }
            """,
            """
                void M()
                {
                    var f = () =>
                    {
                        var result = Do();
                        if (result.IsFailure)
                            return result.Error;
                        return Result.Success();
                    };
                    var g = Task.Run(async () =>
                    {
                        _ = await DoAsync();
                        return Result<int>.Success(1);
                    });
                }
            """
        );

    [Test]
    public async Task Propagate_FixAll_Uses_Distinct_Names() =>
        await VerifyPropagateAsync(
            """
                async Task<Result> M()
                {
                    [|Do()|];
                    [|await DoAsync()|];
                    return Result.Success();
                }
            """,
            """
                async Task<Result> M()
                {
                    var result = Do();
                    if (result.IsFailure)
                        return result.Error;
                    var result2 = await DoAsync();
                    if (result2.IsFailure)
                        return result2.Error;
                    return Result.Success();
                }
            """
        );

    [Test]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task Propagate_Preserves_Line_Endings(string newLine) =>
        await VerifyPropagateAsync(
            Fixture(SyncSource).ReplaceLineEndings(newLine),
            Fixture(SyncFixed).ReplaceLineEndings(newLine),
            wrap: false
        );

    [Test]
    public async Task Propagate_Not_Offered_In_Void() =>
        await AssertOnlyDiscardOfferedAsync(Fixture("    void M() { Do(); }"));

    [Test]
    [Arguments("Result M(bool b) { if (b) Do(); return Result.Success(); }")]
    [Arguments("Result M() { try { } finally { Do(); } return Result.Success(); }")]
    [Arguments("Result M(out int x) { Do(); x = 1; return Result.Success(); }")]
    [Arguments("Result? Maybe() => null; Result M() { Maybe(); return Result.Success(); }")]
    [Arguments("void M() { Action a = () => { Do(); }; }")]
    public async Task Propagate_Not_Offered_When_It_Would_Not_Be_Safe(string member) =>
        await AssertOnlyDiscardOfferedAsync(
            "#nullable enable\n" + Fixture("    " + member)
        );

    [Test]
    public async Task Propagate_Not_Offered_In_Top_Level_Statements() =>
        await AssertOnlyDiscardOfferedAsync(
            """
            using LightningArc.Results;

            Do();

            static Result Do() => Result.Success();
            """
        );

    [Test]
    public async Task Propagate_Fixed_Code_Has_No_LARC002()
    {
        // Propagate_Sync pins SyncFixed as the fix output.
        await AnalyzerVerifier<ResultErrorUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(
            Fixture(SyncFixed)
        );
    }

    [Test]
    [Arguments("Result<Error> M() { Do(); throw null!; }")]
    [Arguments("async Task<Result<Error>> M() { await DoAsync(); throw null!; }")]
    [Arguments("void M() { Func<Result<Error>> f = () => { Do(); throw null!; }; }")]
    public async Task Propagate_Not_Offered_For_Result_Of_Error(string member) =>
        await AssertOnlyDiscardOfferedAsync(Fixture("    " + member));

    [Test]
    public async Task Discard_Not_Offered_When_Underscore_Is_A_Symbol()
    {
        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultDiscardedAnalyzer,
            ResultDiscardedCodeFixProvider
        >(Fixture("    void M() { Func<int, Task> f = async _ => { await DoAsync(); }; }"));

        await Assert.That(string.Join(",", keys)).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments(FixAllScope.ContainingMember, ResultDiscardedCodeFixProvider.PropagateKey, "First", "IsFailure", 2)]
    [Arguments(FixAllScope.ContainingType, ResultDiscardedCodeFixProvider.PropagateKey, "First,Second", "IsFailure", 3)]
    [Arguments(FixAllScope.ContainingMember, nameof(ResultDiscardedCodeFixProvider), "First", "_ = ", 2)]
    [Arguments(FixAllScope.ContainingType, nameof(ResultDiscardedCodeFixProvider), "First,Second", "_ = ", 3)]
    public async Task FixAll_Stays_In_The_Containing_Scope(
        FixAllScope scope,
        string key,
        string changed,
        string marker,
        int fixes
    )
    {
        string source = Fixture(
            """
                Result First()
                {
                    [|Do()|];
                    [|Do()|];
                    return Result.Success();
                }

                Result Second()
                {
                    [|Do()|];
                    return Result.Success();
                }
            }

            class Other
            {
                Result Do() => Result.Success();

                Result Third()
                {
                    [|Do()|];
                    return Result.Success();
                }
            """
        );

        string fixedCode = (
            await CodeFixProbe.ApplyFixAllAsync<
                ResultDiscardedAnalyzer,
                ResultDiscardedCodeFixProvider
            >(source, key, scope)
        )!;

        await Assert.That(CodeFixProbe.ChangedMethods(source, fixedCode)).IsEqualTo(changed);
        await Assert.That(fixedCode.Split(marker).Length - 1).IsEqualTo(fixes);
    }
}
