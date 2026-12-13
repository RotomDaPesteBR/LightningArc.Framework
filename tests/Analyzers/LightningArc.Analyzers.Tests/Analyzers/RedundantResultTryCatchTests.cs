using System.Threading;
using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using LightningArc.Results;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class RedundantResultTryCatchTests
{
    private const string Usings = """
        using System;
        using LightningArc.Results;
        """;

    [Test]
    public async Task Redundant_TryCatch_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    [|try|]
                    {
                        return Result.Success();
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }
            }
            """;

        await AnalyzerVerifier<RedundantResultTryCatchAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task TryCatch_With_Logging_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    try
                    {
                        return Result.Success();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(ex.Message);
                        return Error.Application.Internal();
                    }
                }
            }
            """;

        await AnalyzerVerifier<RedundantResultTryCatchAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task TryCatch_With_Specific_Exception_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    try
                    {
                        return Result.Success();
                    }
                    catch (InvalidOperationException)
                    {
                        return Error.Application.Internal();
                    }
                }
            }
            """;

        await AnalyzerVerifier<RedundantResultTryCatchAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task TryCatch_Returning_Multiple_Statements_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    try
                    {
                        return Result.Success();
                    }
                    catch (Exception)
                    {
                        var e = Error.Application.Internal();
                        return e;
                    }
                }
            }
            """;

        await AnalyzerVerifier<RedundantResultTryCatchAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Redundant_TryCatch_With_Handler_Reference_Reports()
    {
        // Regression pin (renumbering fix): LARC006 fires only when the compilation
        // can see ResultExceptionHandler. The shared verifier references
        // LightningArc.Results.AspNetCore, so the gate is open here and the
        // redundant shape must report.
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    [|try|]
                    {
                        return Result.Success();
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }
            }
            """;

        await AnalyzerVerifier<RedundantResultTryCatchAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Redundant_TryCatch_Without_Handler_Reference_NoDiagnostic()
    {
        // Regression pin (renumbering fix): same try/catch shape as above, but the
        // compilation does not reference LightningArc.Results.AspNetCore, so the
        // middleware cannot cover this code and the rule must stay silent.
        // Reverting the gate (unconditional registration) reports here and fails.
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    try
                    {
                        return Result.Success();
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }
            }
            """;

        await new WithoutAspNetCoreTest(code).RunAsync(CancellationToken.None);
    }

    [Test]
    public async Task Redundant_TryCatch_CodeFix_Should_Splice_Try_Body()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    [|try|]
                    {
                        return Result.Success();
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    return Result.Success();
                }
            }
            """;

        await CodeFixVerifier<
            RedundantResultTryCatchAnalyzer,
            RedundantResultTryCatchCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Redundant_TryCatch_CodeFix_Should_Preserve_Leading_Comment()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    // The middleware already maps exceptions.
                    [|try|]
                    {
                        return Result.Success();
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    // The middleware already maps exceptions.
                    return Result.Success();
                }
            }
            """;

        await CodeFixVerifier<
            RedundantResultTryCatchAnalyzer,
            RedundantResultTryCatchCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Try_With_Finally_Should_Not_Report()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    try
                    {
                        return Foo();
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                    finally
                    {
                        Cleanup();
                    }
                }

                Result Foo() => Result.Success();

                void Cleanup() { }
            }
            """;

        await AnalyzerVerifier<RedundantResultTryCatchAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Catch_With_Filter_Should_Not_Report()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    try
                    {
                        return Result.Success();
                    }
                    catch (Exception ex) when (ex is TimeoutException)
                    {
                        return Error.Application.Internal();
                    }
                }
            }
            """;

        await AnalyzerVerifier<RedundantResultTryCatchAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Fix_Not_Offered_For_Embedded_Try()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(bool flag)
                {
                    if (flag)
                        [|try|]
                        {
                            return Result.Success();
                        }
                        catch (Exception)
                        {
                            return Error.Application.Internal();
                        }

                    return Result.Success();
                }
            }
            """;

        await AssertNoFixOfferedAsync(code);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Splice_Collides()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    [|try|]
                    {
                        var x = 1;
                        return Foo(x);
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }

                    {
                        int x = 2;
                    }
                }

                Result Foo(int value) => Result.Success();
            }
            """;

        await AssertNoFixOfferedAsync(code);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Out_Var_Collides_With_Nested_Local()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(bool flag)
                {
                    if (flag)
                    {
                        int x = 2;
                        Console.WriteLine(x);
                    }

                    [|try|]
                    {
                        int.TryParse("1", out var x);
                        return Foo(x);
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }

                Result Foo(int value) => Result.Success();
            }
            """;

        await AssertNoFixOfferedAsync(code);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Splice_Would_Shadow_A_Member()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                private int x;

                Result Main(bool flag)
                {
                    if (flag)
                    {
                        return Foo(x);
                    }

                    [|try|]
                    {
                        var x = 1;
                        return Foo(x);
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }

                Result Foo(int value) => Result.Success();
            }
            """;

        await AssertNoFixOfferedAsync(code);
    }

    [Test]
    public async Task CodeFix_Should_Splice_Locals_That_Do_Not_Collide()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                private readonly int x = 1;

                Result Main()
                {
                    Console.WriteLine(this.x);

                    [|try|]
                    {
                        var x = 1;
                        return Foo(x);
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }

                Result Foo(int value) => Result.Success();
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                private readonly int x = 1;

                Result Main()
                {
                    Console.WriteLine(this.x);

                    var x = 1;
                    return Foo(x);
                }

                Result Foo(int value) => Result.Success();
            }
            """;

        await CodeFixVerifier<
            RedundantResultTryCatchAnalyzer,
            RedundantResultTryCatchCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Using_Declaration_Would_Outlive_The_Try()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    [|try|]
                    {
                        using var tx = Begin();
                        Write(tx);
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }

                    Notify();
                    return Result.Success();
                }

                IDisposable Begin() => null!;

                void Write(IDisposable tx) { }

                void Notify() { }
            }
            """;

        await AssertNoFixOfferedAsync(code);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Await_Using_Declaration_Would_Outlive_The_Try()
    {
        const string code = $$"""
            {{Usings}}
            using System.Threading.Tasks;

            class Program
            {
                async Task<Result> Main()
                {
                    [|try|]
                    {
                        await using var tx = Begin();
                        Write(tx);
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }

                    Notify();
                    return Result.Success();
                }

                IAsyncDisposable Begin() => null!;

                void Write(IAsyncDisposable tx) { }

                void Notify() { }
            }
            """;

        await AssertNoFixOfferedAsync(code);
    }

    [Test]
    public async Task CodeFix_Should_Splice_Using_Declaration_When_Try_Is_Last()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    [|try|]
                    {
                        using var tx = Begin();
                        return Write(tx);
                    }
                    catch (Exception)
                    {
                        return Error.Application.Internal();
                    }
                }

                IDisposable Begin() => null!;

                Result Write(IDisposable tx) => Result.Success();
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                Result Main()
                {
                    using var tx = Begin();
                    return Write(tx);
                }

                IDisposable Begin() => null!;

                Result Write(IDisposable tx) => Result.Success();
            }
            """;

        await CodeFixVerifier<
            RedundantResultTryCatchAnalyzer,
            RedundantResultTryCatchCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    private static async Task AssertNoFixOfferedAsync(string code)
    {
        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            RedundantResultTryCatchAnalyzer,
            RedundantResultTryCatchCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    // Minimal harness mirroring AnalyzerVerifier.Test but WITHOUT the
    // LightningArc.Results.AspNetCore reference, so ResultExceptionHandler is
    // invisible and the LARC006 compilation gate stays closed. Test-file-only;
    // no production or shared-verifier changes.
    private sealed class WithoutAspNetCoreTest
        : CSharpAnalyzerTest<RedundantResultTryCatchAnalyzer, TUnitVerifier>
    {
        public WithoutAspNetCoreTest(string source)
        {
            TestCode = source;
            ReferenceAssemblies = ReferenceAssemblies.Net.Net100;
            TestState.AdditionalReferences.Add(typeof(Result).Assembly);
            CompilerDiagnostics = CompilerDiagnostics.Warnings;
            DisabledDiagnostics.Add("CS1591");
            DisabledDiagnostics.Add("CS8604");
            DisabledDiagnostics.Add("CS1701");
            DisabledDiagnostics.Add("CS8019");
        }
    }
}
