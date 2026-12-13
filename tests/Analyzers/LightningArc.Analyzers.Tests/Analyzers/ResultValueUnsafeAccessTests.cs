using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using LightningArc.Results;
using Microsoft.CodeAnalysis.CodeFixes;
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

        await VerifyWrapAsync(code, fixedCode);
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
            .IsEqualTo(WrapTitle);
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

        await VerifyWrapAsync(code, fixedCode);
    }

    [Test]
    public async Task Wrap_Applied_Twice_Uses_Distinct_Names()
    {
        string code = InClass(
            """
            void M(Result<int> a, Result<int> b)
            {
                Use(a.[|Value|]);
                Use(b.[|Value|]);
            }
            """
        );
        await VerifyWrapAsync(
            code,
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
            )
        );
    }

    [Test]
    public async Task Wrap_Action_Has_No_Equivalence_Key()
    {
        // Without a key, no Fix All is offered for the action: skipping a statement on failure
        // is a decision to take at each site.
        var actions = await CodeFixProbe.GetOfferedActionsAsync<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >(
            InClass(
                """
                Result<int> M(Result<int> r)
                {
                    Use(r.[|Value|]);
                    return 0;
                }
                """
            )
        );

        await Assert.That(actions.Count).IsEqualTo(2);
        await Assert
            .That(actions[0].EquivalenceKey)
            .IsEqualTo(ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey);
        await Assert.That(actions[1].Title).IsEqualTo(WrapTitle);
        await Assert.That(actions[1].EquivalenceKey).IsNull();
    }

    [Test]
    public async Task FixAll_Without_A_Key_Changes_Nothing()
    {
        // A host may still ask for Fix All with no key; it must not wrap.
        string source = InClass(
            """
            void M(Result<int> a, Result<int> b)
            {
                Use(a.[|Value|]);
                Use(b.[|Value|]);
            }
            """
        );

        string? fixedCode = await CodeFixProbe.ApplyFixAllAsync<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >(source, equivalenceKey: null, FixAllScope.Document);

        await Assert
            .That(fixedCode)
            .IsEqualTo(source.Replace("[|", "").Replace("|]", "").ReplaceLineEndings("\n"));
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
    [Arguments("Use(results.Select(x => x.[|Value|]).ToList());")]
    [Arguments("Use((from x in results select x.[|Value|]).ToList());")]
    [Arguments("Use(Get(out var other) + other.[|Value|]);")]
    [Arguments("Register(() => r.[|Value|]);")]
    [Arguments("Register(delegate { Use(0); }, () => r.[|Value|]);")]
    public async Task Wrap_Not_Offered_Across_Deferred_Or_Inner_Scopes(string statement)
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >(
            $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using LightningArc.Results;

            class Program
            {
                static void Use<T>(T value) { }

                static void Register(Func<int> callback) { }

                static void Register(Action first, Func<int> callback) { }

                static int Get(out Result<int> other)
                {
                    other = Result.Success(1);
                    return 0;
                }

                void M(Result<int> r, List<Result<int>> results)
                {
                    {{statement}}
                }
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("var x = r.[|Value|];\nSystem.Console.WriteLine(x);")]
    [Arguments("int x;\nx = r.[|Value|];\nSystem.Console.WriteLine(x);")]
    public async Task Wrap_Not_Offered_In_TopLevel_Program_When_Local_Used_Later(string statements)
    {
        var keys = await GetTopLevelKeysAsync(statements);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Wrap_Offered_In_TopLevel_Program_When_Local_Unused()
    {
        var keys = await GetTopLevelKeysAsync("var x = r.[|Value|];");

        await Assert
            .That(string.Join(",", keys))
            .IsEqualTo(WrapTitle);
    }

    [Test]
    [Arguments("AggregateError", "return null!;")]
    [Arguments("async Task<AggregateError>", "await Task.Yield();\nreturn null!;")]
    public async Task EarlyReturn_Not_Offered_For_Error_Derived_Return_Type(
        string returnType,
        string tail
    )
    {
        var keys = await GetOfferedKeysAsync(
            $$"""
            {{returnType}} M(Result<int> r)
            {
                var x = r.[|Value|];
                {{tail}}
            }
            """
        );

        await Assert
            .That(keys)
            .DoesNotContain(ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey);
    }

    [Test]
    [Arguments("var x = flag ? r.[|Value|] : 0;")]
    [Arguments("if (flag && r.[|Value|] > 0) { }")]
    [Arguments("for (var i = 0; flag; i += r.[|Value|]) { }")]
    [Arguments("do { } while (r.[|Value|] > 0);")]
    public async Task EarlyReturn_Not_Offered_For_Conditional_Access(string statement)
    {
        var keys = await GetOfferedKeysAsync(
            $$"""
            Result<int> M(Result<int> r, bool flag)
            {
                {{statement}}
                return 0;
            }
            """
        );

        await Assert
            .That(keys)
            .DoesNotContain(ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey);
    }

    [Test]
    [Arguments("if (flag)\n{\n    Use(flag ? r.[|Value|] : 0);\n}")]
    [Arguments("Use(flag ? r.[|Value|] : 0);")]
    [Arguments("if (flag)\n    Use(r.[|Value|]);")]
    public async Task EarlyReturn_Anchor_Skips_Conditional_And_Nested_Reads(string earlier)
    {
        CodeFixTest test = new()
        {
            CodeActionEquivalenceKey = ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey,
            TestCode = InClass(
                $$"""
                Result<int> M(Result<int> r, bool flag)
                {
                {{Indent(earlier)}}
                    Use(r.[|Value|]);
                    return 0;
                }
                """
            ),
            FixedCode = InClass(
                $$"""
                Result<int> M(Result<int> r, bool flag)
                {
                {{Indent(earlier)}}
                    if (r.IsFailure)
                        return r.Error;
                    Use(r.Value);
                    return 0;
                }
                """
            ),
        };
        // The earlier, unfixable read is still reported after the fix.
        test.FixedState.MarkupHandling = MarkupMode.Allow;

        await test.RunAsync(CancellationToken.None);
    }

    [Test]
    [Arguments("// keep me")]
    [Arguments("#if DEBUG\nUse(0);\n#endif")]
    [Arguments("#region Keep\nUse(0);\n#endregion")]
    public async Task Wrap_Preserves_Leading_Trivia(string leading)
    {
        await VerifyWrapAsync(
            InClass(
                $$"""
                void M(Result<int> r)
                {
                {{Indent(leading)}}
                    Use(r.[|Value|]);
                }
                """
            ),
            InClass(
                    $$"""
                    void M(Result<int> r)
                    {
                    {{Indent(leading)}}
                        if (r.TryGetValue(out var value))
                        {
                            Use(value);
                        }
                    }
                    """
                )
                // The formatter indents a directive that moves onto the new 'if'.
                .Replace("\n#endregion", "\n        #endregion"));
    }

    [Test]
    public async Task EarlyReturn_Stays_Outside_Preceding_Conditional_Directive()
    {
        await VerifyEarlyReturnAsync(
            """
            Result<int> M(Result<int> r)
            {
            #if DEBUG
                Use(0);
            #endif
                // keep me
                return r.[|Value|];
            }
            """,
            """
            Result<int> M(Result<int> r)
            {
            #if DEBUG
                Use(0);
            #endif
                if (r.IsFailure)
                    return r.Error;
                // keep me
                return r.Value;
            }
            """
        );
    }

    private static Task<IReadOnlyList<string>> GetTopLevelKeysAsync(string statements) =>
        CodeFixProbe.GetOfferedKeysAsync<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >($"using LightningArc.Results;\nResult<int> r = Result.Success(1);\n{statements}\n");

    [Test]
    [Arguments("items.Select(a => a.IsSuccess ? a.Value : 0)")]
    [Arguments("Run(() => { var a = Result.Success(2); return a.Value!; })")]
    public async Task Wrap_Does_Not_Rewrite_Shadowing_Receiver(string second)
    {
        await VerifyWrapOfAsync($"Use2(a.[|Value|], {second});", $"Use2(value, {second});");
    }

    [Test]
    public async Task Wrap_Does_Not_Rewrite_Inside_Nameof()
    {
        await VerifyWrapOfAsync(
            "Use2(a.[|Value|], nameof(a.[|Value|]));",
            "Use2(value, nameof(a.Value));"
        );
    }

    [Test]
    public async Task Nothing_Offered_For_Access_Inside_Nameof()
    {
        var keys = await GetOfferedKeysAsync(
            """
            Result<int> M(Result<int> r)
            {
                Use(nameof(r.[|Value|]));
                return r;
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("Use(Log() + Get().[|Value|]);")]
    [Arguments("Use(Log() + all[0].[|Value|]);")]
    [Arguments("Use(Log() + Get().Self.[|Value|]);")]
    [Arguments("Use((r = Get()).IsSuccess.ToString() + r.[|Value|]);")]
    [Arguments("Use((field = Get()).IsSuccess.ToString() + field.[|Value|]);")]
    public async Task Wrap_Not_Offered_When_Receiver_Evaluation_Would_Move(string statement)
    {
        var keys = await GetOfferedKeysAsync(
            $$"""
            class Holder
            {
                public Result<int> Self = Result.Success(1);
            }

            Holder Get2() => new Holder();

            static Result<int> Get() => Result.Success(1);

            static int Log() => 0;

            Result<int> field = Result.Success(1);

            void M(Result<int> r, Result<int>[] all)
            {
                {{statement.Replace("Get().Self", "Get2().Self")}}
            }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("field")]
    [Arguments("this.field")]
    [Arguments("Shared")]
    [Arguments("Program.Shared")]
    [Arguments("this.holder.Inner")]
    public async Task Wrap_Offered_For_Side_Effect_Free_Receiver(string receiver)
    {
        var keys = await GetOfferedKeysAsync(
            $$"""
            class Holder
            {
                public Result<int> Inner { get; } = Result.Success(1);
            }

            Result<int> field = Result.Success(1);
            Holder holder = new Holder();

            static Result<int> Shared { get; } = Result.Success(1);

            void M()
            {
                Use({{receiver}}.[|Value|]);
            }
            """
        );

        await Assert.That(keys).Contains(WrapTitle);
    }

    private static Task VerifyWrapOfAsync(string statement, string fixedStatement)
    {
        static string Program(string body) =>
            InClass(
                $$"""
                static void Use2(int first, object second) { }

                static int Run(Func<int> callback) => callback();

                void M(Result<int> a, List<Result<int>> items)
                {
                {{Indent(body)}}
                }
                """
            );

        return VerifyWrapAsync(
            Program(statement),
            Program($"if (a.TryGetValue(out var value))\n{{\n    {fixedStatement}\n}}"));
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
            using System.Collections.Generic;
            using System.IO;
            using System.Linq;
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
                .Select(line => line.Length == 0 || line.StartsWith('#') ? line : "    " + line)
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

    private const string WrapTitle = "Use TryGetValue instead";

    // The wrap has no equivalence key, so it is selected by position: index 0, as none of these
    // fixtures offers the early return before it. Hosts offer no Fix All without a
    // key, so the harness must not check one.
    private static Task VerifyWrapAsync(string code, string fixedCode) =>
        new CodeFixTest
        {
            TestCode = code,
            FixedCode = fixedCode,
            CodeActionIndex = 0,
            CodeFixTestBehaviors = CodeFixTestBehaviors.SkipFixAllCheck,
        }.RunAsync(CancellationToken.None);

    private static Task<IReadOnlyList<string>> GetOfferedKeysAsync(string members) =>
        CodeFixProbe.GetOfferedKeysAsync<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >(InClass(members));

    private sealed class CodeFixTest
        : CSharpCodeFixTest<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider,
            TUnitVerifier
        >
    {
        public CodeFixTest()
        {
            ReferenceAssemblies = ReferenceAssemblies.Net.Net100;
            foreach (var assembly in CodeFixReferences.Assemblies)
            {
                TestState.AdditionalReferences.Add(assembly);
            }

            // As in CodeFixVerifier: a fix that introduces a compiler warning must fail.
            CompilerDiagnostics = CompilerDiagnostics.Warnings;
            DisabledDiagnostics.Add("CS1591");
        }
    }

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

    [Test]
    [Arguments("Result<Error> M(Result<int> r) { var x = r.Value; throw null!; }")]
    [Arguments("async Task<Result<Error>> M(Result<int> r) { await Task.Yield(); var x = r.Value; throw null!; }")]
    [Arguments("void M() { Func<Result<int>, Result<Error>> f = r => { var x = r.Value; throw null!; }; }")]
    [Arguments("Result M(Result<int> r) { try { } finally { var x = r.Value; } return Result.Success(); }")]
    [Arguments("Result M(Result<int> r, out int o) { var x = r.Value; o = 1; return Result.Success(); }")]
    [Arguments("Result M(Result<int> r, out int o) { o = r.Value; return Result.Success(); }")]
    [Arguments("int _f; ref Result M(Result<int> r) { var x = r.Value; throw null!; }")]
    public async Task EarlyReturn_Not_Offered_When_Return_Would_Not_Compile(string member)
    {
        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            ResultValueUnsafeAccessAnalyzer,
            ResultValueUnsafeAccessCodeFixProvider
        >(
            $$"""
            using System;
            using System.Threading.Tasks;
            using LightningArc.Results;

            class Program
            {
                {{member}}
            }
            """
        );

        await Assert
            .That(keys.Contains(ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey))
            .IsFalse();
    }

    [Test]
    [Arguments(FixAllScope.ContainingMember, "First", 2)]
    [Arguments(FixAllScope.ContainingType, "First,Second", 3)]
    public async Task EarlyReturn_FixAll_Stays_In_The_Containing_Scope(
        FixAllScope scope,
        string changed,
        int guards
    )
    {
        string source = InClass(
            """
            Result<int> First(Result<int> a, Result<int> b)
            {
                return a.[|Value|] + b.[|Value|];
            }

            Result<int> Second(Result<int> c)
            {
                return c.[|Value|];
            }
            }

            class Other
            {
            Result<int> Third(Result<int> d)
            {
                return d.[|Value|];
            }
            """
        );

        string fixedCode = (
            await CodeFixProbe.ApplyFixAllAsync<
                ResultValueUnsafeAccessAnalyzer,
                ResultValueUnsafeAccessCodeFixProvider
            >(source, ResultValueUnsafeAccessCodeFixProvider.EarlyReturnKey, scope)
        )!;

        await Assert.That(CodeFixProbe.ChangedMethods(source, fixedCode)).IsEqualTo(changed);
        await Assert.That(fixedCode.Split(".IsFailure").Length - 1).IsEqualTo(guards);
    }
}
