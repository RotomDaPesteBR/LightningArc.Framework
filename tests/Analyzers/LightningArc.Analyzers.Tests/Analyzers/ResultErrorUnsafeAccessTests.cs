using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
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
}
