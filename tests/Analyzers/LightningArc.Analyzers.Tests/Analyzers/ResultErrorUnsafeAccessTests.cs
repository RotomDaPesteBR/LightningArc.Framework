using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using Microsoft.CodeAnalysis.CodeFixes;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class ResultErrorUnsafeAccessTests
{
    private const string Usings = """
        using LightningArc.Results;
        """;

    [Test]
    public async Task Error_Access_Without_Guard_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result result)
                {
                    var x = result.[|Error|];
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Error_Access_With_IsFailure_Guard_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result result)
                {
                    if (result.IsFailure)
                    {
                        var x = result.Error;
                    }
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Error_Access_With_NullForgiving_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result result)
                {
                    var x = result.Error!;
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Error_After_IsSuccess_Early_Return_NoDiagnostic()
    {
        // Regression pin (renumbering fix): mirror of the LARC001 early-exit pin.
        // IsGuardedByPrecedingExit with triggerProperty "IsSuccess" proves this
        // safe; a wrapping-guard-only check false-positives here.
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Error Main(Result result)
                {
                    if (result.IsSuccess)
                    {
                        return Error.Application.Internal();
                    }
                    return result.Error;
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Error_Access_CodeFix_Should_Wrap_In_TryGetError()
    {
        string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result result)
                {
                    var x = result.[|Error|];
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result result)
                {
                    if (result.TryGetError(out var error))
                    {
                        var x = error;
                    }
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            code,
            fixedCode,
            ResultErrorUnsafeAccessCodeFixProvider.TryGetErrorKey
        );
    }

    [Test]
    public async Task Wrap_Not_Offered_For_Return()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Error M(Result r)
                {
                    return r.[|Error|];
                }
            }
            """;

        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Uses_Unique_Name()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object value) { }

                void M(Result r, int error)
                {
                    Use(r.[|Error|]);
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object value) { }

                void M(Result r, int error)
                {
                    if (r.TryGetError(out var error2))
                    {
                        Use(error2);
                    }
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            code,
            fixedCode,
            ResultErrorUnsafeAccessCodeFixProvider.TryGetErrorKey
        );
    }

    [Test]
    public async Task Wrap_FixAll_Two_Statements_Uses_Distinct_Names()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object value) { }

                void M(Result a, Result b)
                {
                    Use(a.[|Error|]);
                    Use(b.[|Error|]);
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object value) { }

                void M(Result a, Result b)
                {
                    if (a.TryGetError(out var error))
                    {
                        Use(error);
                    }

                    if (b.TryGetError(out var error2))
                    {
                        Use(error2);
                    }
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            code,
            fixedCode,
            ResultErrorUnsafeAccessCodeFixProvider.TryGetErrorKey
        );
    }

    [Test]
    public async Task Wrap_Not_Offered_For_Conditional_Access_Evaluation()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object? value) { }

                void M(Result r, bool flag)
                {
                    Use(flag ? r.[|Error|] : null);
                }
            }
            """;

        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("Register(() => r.[|Error|]);")]
    [Arguments("Use(Get(out var other) + other.[|Error|].ToString());")]
    public async Task Wrap_Not_Offered_Across_Deferred_Or_Inner_Scopes(string statement)
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >(
            $$"""
            using System;
            using LightningArc.Results;

            class Program
            {
                static void Use(object value) { }

                static void Register(Func<Error> callback) { }

                static int Get(out Result other)
                {
                    other = Result.Success();
                    return 0;
                }

                void M(Result r)
                {
                    {{statement}}
                }
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Not_Offered_In_TopLevel_Program_When_Local_Used_Later()
    {
        const string code = """
            using LightningArc.Results;

            Result r = Result.Success();
            var x = r.[|Error|];
            System.Console.WriteLine(x);
            """;

        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Preserves_Leading_Trivia()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object value) { }

                void M(Result r)
                {
                    // keep me
                    Use(r.[|Error|]);
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object value) { }

                void M(Result r)
                {
                    // keep me
                    if (r.TryGetError(out var error))
                    {
                        Use(error);
                    }
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            code,
            fixedCode,
            ResultErrorUnsafeAccessCodeFixProvider.TryGetErrorKey
        );
    }

    [Test]
    [Arguments("items.Select(a => a.IsFailure ? a.Error : null)")]
    [Arguments("nameof(a.Error)")]
    public async Task Wrap_Rewrites_Only_The_Flagged_Receiver(string second)
    {
        // A 'nameof' operand is flagged by the analyzer too; a lambda's own access is not.
        string flagged = second.StartsWith("nameof", StringComparison.Ordinal)
            ? "nameof(a.[|Error|])"
            : second;

        string Program(string body) =>
            $$"""
                using System.Collections.Generic;
                using System.Linq;
                {{Usings}}

                class Program
                {
                    static void Use(object first, object second) { }

                    void M(Result a, List<Result> items)
                    {
                {{body}}
                    }
                }
                """.ReplaceLineEndings();

        await CodeFixVerifier<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            Program($"        Use(a.[|Error|], {flagged});"),
            Program(
                $"        if (a.TryGetError(out var error))\n        {{\n            Use(error, {second});\n        }}"
            ),
            ResultErrorUnsafeAccessCodeFixProvider.TryGetErrorKey
        );
    }

    [Test]
    public async Task Wrap_Not_Offered_For_Invocation_Receiver()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object first, object second) { }

                static object Log() => "";

                static Result Get() => Result.Success();

                void M()
                {
                    Use(Log(), Get().[|Error|]);
                }
            }
            """;

        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultErrorUnsafeAccessAnalyzer,
            ResultErrorUnsafeAccessCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments(FixAllScope.ContainingMember, "First", 2)]
    [Arguments(FixAllScope.ContainingType, "First,Second", 3)]
    public async Task Wrap_FixAll_Stays_In_The_Containing_Scope(
        FixAllScope scope,
        string changed,
        int wraps
    )
    {
        const string source = $$"""
            {{Usings}}

            class Program
            {
                static void Use(object value) { }

                void First(Result a, Result b)
                {
                    Use(a.[|Error|]);
                    Use(b.[|Error|]);
                }

                void Second(Result c)
                {
                    Use(c.[|Error|]);
                }
            }

            class Other
            {
                static void Use(object value) { }

                void Third(Result d)
                {
                    Use(d.[|Error|]);
                }
            }
            """;

        string fixedCode = (
            await CodeFixProbe.ApplyFixAllAsync<
                ResultErrorUnsafeAccessAnalyzer,
                ResultErrorUnsafeAccessCodeFixProvider
            >(source, ResultErrorUnsafeAccessCodeFixProvider.TryGetErrorKey, scope)
        )!;

        await Assert.That(CodeFixProbe.ChangedMethods(source, fixedCode)).IsEqualTo(changed);
        await Assert.That(fixedCode.Split(".TryGetError(").Length - 1).IsEqualTo(wraps);
    }
}
