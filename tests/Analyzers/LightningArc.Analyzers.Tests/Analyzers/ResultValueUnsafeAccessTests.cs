using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using LightningArc.Results;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class ResultValueUnsafeAccessTests
{
    private const string Usings = """
        using LightningArc.Results;
        """;

    [Test]
    public async Task Value_Access_Without_Guard_Should_Report_Diagnostic()
    {
        string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result<int> result)
                {
                    var x = result.[|Value|];
                }
            }
            """;

        await AnalyzerVerifier<ResultValueUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Value_Access_With_IsSuccess_Guard_Should_Not_Report_Diagnostic()
    {
        string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result<int> result)
                {
                    if (result.IsSuccess)
                    {
                        var x = result.Value;
                    }
                }
            }
            """;

        await AnalyzerVerifier<ResultValueUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Value_Access_With_NullForgiving_Should_Not_Report_Diagnostic()
    {
        string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result<int> result)
                {
                    var x = result.Value!;
                }
            }
            """;

        await AnalyzerVerifier<ResultValueUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Value_Access_In_Ternary_With_Guard_Should_Not_Report_Diagnostic()
    {
        string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result<int> result)
                {
                    var x = result.IsSuccess ? result.Value : 0;
                }
            }
            """;

        await AnalyzerVerifier<ResultValueUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Value_After_IsFailure_Early_Return_NoDiagnostic()
    {
        // Regression pin (renumbering fix): ResultAccessSafetyRecognizer.IsGuardedByPrecedingExit
        // recognizes the early-return guard-clause idiom. A wrapping-guard-only check
        // false-positives here, so reverting the fix makes this report and fail.
        string code = $$"""
            {{Usings}}

            class Program
            {
                int Main(Result<int> result)
                {
                    if (result.IsFailure)
                    {
                        return -1;
                    }
                    return result.Value;
                }
            }
            """;

        await AnalyzerVerifier<ResultValueUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task NonGenericResult_HasNoValueMember_WideningIsSafe()
    {
        // Pin for GAP-6: `Value` exists only on generic `Result<TValue>`
        // (Result.cs:410 inside `Result<TValue>`); non-generic `Result` has
        // no `Value` member. The analyzer deliberately widens beyond
        // generic-only (see comment in ResultValueUnsafeAccessAnalyzer), so
        // ordinary non-generic use must stay silent.
        string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result result)
                {
                    if (result.IsSuccess)
                    {
                    }
                }
            }
            """;

        await AnalyzerVerifier<ResultValueUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task NonGenericResult_ValueAccess_StillReports_WideningPin()
    {
        // Pin for GAP-6 widening: the check deliberately matches any Result
        // (generic or not). A `.Value` access on non-generic `Result` only
        // occurs in code that already fails to compile (no such member), so
        // firing here is a redundant diagnostic on broken code, not a false
        // positive on valid code. Narrowing the check back to generic-only
        // makes this test fail.
        // Uses a test-file-only harness with CompilerDiagnostics.None so the
        // inevitable CS1061 (no `Value` on non-generic `Result`) does not
        // pollute the analyzer assertion.
        string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result result)
                {
                    var x = result.[|Value|];
                }
            }
            """;

        var test = new BrokenCodeTest(code);
        await test.RunAsync(CancellationToken.None);
    }

    [Test]
    public async Task Value_Access_CodeFix_Should_Wrap_In_TryGetValue()
    {
        string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result<int> result)
                {
                    var x = result.[|Value|];
                }
            }
            """;

        string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                void Main(Result<int> result)
                {
                    if (result.TryGetValue(out var value))
                    {
                        var x = value;
                    }
                }
            }
            """;

        await CodeFixVerifier<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            code,
            fixedCode,
            ResultValueUnsafeAccessCodeFixProvider.TryGetValueKey
        );
    }

    [Test]
    public async Task EarlyReturn_Before_Declaration_Keeps_Scope()
    {
        await VerifyEarlyReturnAsync(
            """
            Result<int> M(Result<int> r)
            {
                var x = r.[|Value|];
                return x + 1;
            }
            """,
            """
            Result<int> M(Result<int> r)
            {
                if (r.IsFailure)
                    return r.Error;
                var x = r.Value;
                return x + 1;
            }
            """
        );
    }

    [Test]
    public async Task EarlyReturn_Async_Task_Result()
    {
        await VerifyEarlyReturnAsync(
            """
            async Task<Result> M(Result<int> r)
            {
                await Task.Yield();
                Use(r.[|Value|]);
                return Result.Success();
            }
            """,
            """
            async Task<Result> M(Result<int> r)
            {
                await Task.Yield();
                if (r.IsFailure)
                    return r.Error;
                Use(r.Value);
                return Result.Success();
            }
            """
        );
    }

    [Test]
    public async Task EarlyReturn_Not_Offered_In_Void_Method()
    {
        var keys = await GetOfferedKeysAsync(
            """
            void M(Result<int> r)
            {
                Use(r.[|Value|]);
            }
            """
        );

        await Assert
            .That(string.Join(",", keys))
            .IsEqualTo(ResultValueUnsafeAccessCodeFixProvider.TryGetValueKey);
    }

    [Test]
    public async Task EarlyReturn_Not_Offered_For_Invocation_Receiver()
    {
        var keys = await GetOfferedKeysAsync(
            """
            Result<int> Get() => Result.Success(1);

            Result<int> M()
            {
                var x = Get().[|Value|];
                return x;
            }
            """
        );

        await Assert
            .That(keys)
            .DoesNotContain(ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey);
    }

    [Test]
    public async Task EarlyReturn_Inside_Lambda_Uses_Lambda_Return_Type()
    {
        await VerifyEarlyReturnAsync(
            """
            void M(Result<int> r)
            {
                Func<Result<int>> f = () =>
                {
                    var x = r.[|Value|];
                    return x;
                };
            }
            """,
            """
            void M(Result<int> r)
            {
                Func<Result<int>> f = () =>
                {
                    if (r.IsFailure)
                        return r.Error;
                    var x = r.Value;
                    return x;
                };
            }
            """
        );
    }

    [Test]
    public async Task EarlyReturn_FixAll_Same_Receiver_Inserts_One_Guard()
    {
        await VerifyEarlyReturnAsync(
            """
            Result<int> M(Result<int> r)
            {
                var a = r.[|Value|];
                var b = r.[|Value|];
                return a + b;
            }
            """,
            """
            Result<int> M(Result<int> r)
            {
                if (r.IsFailure)
                    return r.Error;
                var a = r.Value;
                var b = r.Value;
                return a + b;
            }
            """
        );
    }

    [Test]
    public async Task EarlyReturn_Fixed_Code_Has_No_LARC002()
    {
        string fixedCode = InClass(
            """
            Result<int> M(Result<int> r)
            {
                if (r.IsFailure)
                    return r.Error;
                var x = r.Value;
                return x + 1;
            }
            """
        );

        await AnalyzerVerifier<ResultErrorUnsafeAccessAnalyzer>.VerifyAnalyzerAsync(fixedCode);
    }

    [Test]
    public async Task EarlyReturn_Not_Offered_For_Expression_Bodied_Lambda()
    {
        // The nearest function is the lambda, but the only statement belongs to M.
        var keys = await GetOfferedKeysAsync(
            """
            void M(Result<int> r)
            {
                Func<Result<int>> f = () => r.[|Value|];
                Use(f);
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task EarlyReturn_Not_Offered_When_Receiver_Declared_In_Anchor_Statement()
    {
        var keys = await GetOfferedKeysAsync(
            """
            void Get(out Result<int> r) => r = Result.Success(1);

            Result<int> M()
            {
                while (Check(out var r) && r.[|Value|] > 0)
                {
                }
                return 0;
            }

            bool Check(out Result<int> r)
            {
                r = Result.Success(1);
                return true;
            }
            """
        );

        await Assert
            .That(keys)
            .DoesNotContain(ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey);
    }

    [Test]
    public async Task EarlyReturn_Not_Offered_When_Receiver_Written_Before_Access()
    {
        // A guard before the statement would check the value that is about to be replaced.
        var keys = await GetOfferedKeysAsync(
            """
            Result<int> M(Result<int> r)
            {
                Use((r = Result.Success(2), r.[|Value|]));
                return 0;
            }
            """
        );

        await Assert
            .That(keys)
            .DoesNotContain(ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey);
    }

    [Test]
    public async Task Wrap_Not_Offered_When_Declared_Local_Used_Later()
    {
        var keys = await GetOfferedKeysAsync(
            """
            void M(Result<int> r)
            {
                var x = r.[|Value|];
                Use(x);
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Not_Offered_When_Out_Variable_Used_Later()
    {
        var keys = await GetOfferedKeysAsync(
            """
            void Split(int value, out int half) => half = value / 2;

            void M(Result<int> r)
            {
                Split(r.[|Value|], out var half);
                Use(half);
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Not_Offered_When_Assigned_Local_Would_Be_Left_Unassigned()
    {
        var keys = await GetOfferedKeysAsync(
            """
            void M(Result<int> r)
            {
                int x;
                x = r.[|Value|];
                Use(x);
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Not_Offered_For_Using_Declaration()
    {
        var keys = await GetOfferedKeysAsync(
            """
            void M(Result<MemoryStream> r)
            {
                using var stream = r.[|Value|];
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Not_Offered_Before_Else()
    {
        // Wrapping would let the 'else' rebind to the inserted 'if'.
        var keys = await GetOfferedKeysAsync(
            """
            void M(Result<int> r, bool flag)
            {
                if (flag)
                    Use(r.[|Value|]);
                else
                    Use(0);
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Not_Offered_For_Return()
    {
        var keys = await GetOfferedKeysAsync(
            """
            int M(Result<int> r)
            {
                return r.[|Value|];
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Uses_Unique_Name()
    {
        string code = InClass(
            """
            void M(Result<int> r, int value)
            {
                Use(r.[|Value|]);
            }
            """
        );

        string fixedCode = InClass(
            """
            void M(Result<int> r, int value)
            {
                if (r.TryGetValue(out var value2))
                {
                    Use(value2);
                }
            }
            """
        );

        await CodeFixVerifier<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            code,
            fixedCode,
            ResultValueUnsafeAccessCodeFixProvider.TryGetValueKey
        );
    }

    [Test]
    public async Task Wrap_FixAll_Two_Statements_Uses_Distinct_Names()
    {
        await CodeFixVerifier<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            InClass(
                """
                void M(Result<int> a, Result<int> b)
                {
                    Use(a.[|Value|]);
                    Use(b.[|Value|]);
                }
                """
            ),
            InClass(
                """
                void M(Result<int> a, Result<int> b)
                {
                    if (a.TryGetValue(out var value))
                    {
                        Use(value);
                    }

                    if (b.TryGetValue(out var value2))
                    {
                        Use(value2);
                    }
                }
                """
            ),
            ResultValueUnsafeAccessCodeFixProvider.TryGetValueKey
        );
    }

    [Test]
    public async Task EarlyReturn_FixAll_Two_Receivers_Inserts_One_Guard_Each()
    {
        await VerifyEarlyReturnAsync(
            """
            Result<int> M(Result<int> a, Result<int> b)
            {
                var sum = a.[|Value|] + b.[|Value|];
                return sum + a.[|Value|];
            }
            """,
            """
            Result<int> M(Result<int> a, Result<int> b)
            {
                if (a.IsFailure)
                    return a.Error;
                if (b.IsFailure)
                    return b.Error;
                var sum = a.Value + b.Value;
                return sum + a.Value;
            }
            """
        );
    }

    [Test]
    [Arguments("Use(flag ? r.[|Value|] : 0);")]
    [Arguments("Use(flag ? 0 : r.[|Value|]);")]
    [Arguments("Use(flag && r.[|Value|] > 0);")]
    [Arguments("Use(flag || r.[|Value|] > 0);")]
    [Arguments("Use(text ?? r.[|Value|].ToString());")]
    [Arguments("text ??= r.[|Value|].ToString();")]
    [Arguments("text?.IndexOf((char)r.[|Value|]);")]
    [Arguments("Use(flag switch { true => r.[|Value|], _ => 0 });")]
    public async Task Wrap_Not_Offered_For_Conditional_Access_Evaluation(string statement)
    {
        var keys = await GetOfferedKeysAsync(
            $$"""
            void M(Result<int> r, bool flag, string text)
            {
                {{statement}}
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Value_In_ExpressionBodied_Member_Offers_No_Statement_Fix()
    {
        var keys = await GetOfferedKeysAsync("int M(Result<int> r) => r.[|Value|];");

        await Assert.That(keys).IsEmpty();
    }

    /// <summary>
    /// Wraps class members in a compilable program with a generic <c>Use</c> sink.
    /// </summary>
    private static string InClass(string members) =>
        $$"""
            using System;
            using System.IO;
            using System.Threading.Tasks;
            {{Usings}}

            class Program
            {
                static void Use<T>(T value) { }

            {{Indent(members)}}
            }
            """.ReplaceLineEndings();

    private static string Indent(string text) =>
        string.Join(
            "\n",
            text.ReplaceLineEndings("\n")
                .Split('\n')
                .Select(line => line.Length == 0 ? line : "    " + line)
        );

    private static Task VerifyEarlyReturnAsync(string members, string fixedMembers) =>
        CodeFixVerifier<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >.VerifyCodeFixAsync(
            InClass(members),
            InClass(fixedMembers),
            ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey
        );

    private static Task<IReadOnlyList<string>> GetOfferedKeysAsync(string members) =>
        CodeFixProbe.GetOfferedKeysAsync<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >(InClass(members));

    // Minimal harness mirroring AnalyzerVerifier<T>.Test but with
    // CompilerDiagnostics.None, so snippets that are intentionally
    // not-compiling (`.Value` on non-generic `Result`, which has no such
    // member) assert only the analyzer diagnostic. Test-file-only; no
    // production or shared-verifier changes.
    private sealed class BrokenCodeTest
        : CSharpAnalyzerTest<ResultValueUnsafeAccessAnalyzer, TUnitVerifier>
    {
        public BrokenCodeTest(string source)
        {
            TestCode = source;
            ReferenceAssemblies = ReferenceAssemblies.Net.Net100;
            TestState.AdditionalReferences.Add(typeof(Result).Assembly);
            CompilerDiagnostics = CompilerDiagnostics.None;
        }
    }
}
