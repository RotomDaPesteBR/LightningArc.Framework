using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using VerifyAn = LightningArc.Analyzers.Tests.Verifiers.AnalyzerVerifier<LightningArc.Analyzers.ErrorDiscardedAnalyzer>;
using VerifyFix = LightningArc.Analyzers.Tests.Verifiers.CodeFixVerifier<
    LightningArc.Analyzers.ErrorDiscardedAnalyzer,
    LightningArc.Analyzers.CodeFixes.ErrorDiscardedCodeFixProvider>;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class ErrorDiscardedTests
{
    private const string _usings = """
        using LightningArc.Results;
        using System.Collections.Generic;
        using System.Threading.Tasks;

        """;

    private static string InClass(string members) =>
        _usings
        + $$"""
            class C
            {
                {{members}}
            }
            """;

    private static string Guard(string statement) =>
        InClass(
            $$"""
            Result M(bool bad)
                {
                    if (bad)
                    {
                        {{statement}}
                    }

                    return Result.Success();
                }
            """
        );

    private static async Task AssertNoFix(string source)
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            ErrorDiscardedAnalyzer,
            ErrorDiscardedCodeFixProvider
        >(source);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Bare_Error_Factory_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(
            Guard("""[|Error.Validation.MissingField("name")|];""")
        );

    [Test]
    public async Task Bare_Derived_Error_Creation_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InClass(
                """
                class MyError : Error
                    {
                        public MyError() : base(1, 1, "x") { }
                    }

                    void M()
                    {
                        [|new MyError()|];
                    }
                """
            )
        );

    // A bare member access is not a statement (CS0201), but it is still a dropped error.
    [Test]
    public async Task Bare_Error_Member_Access_Reports() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InClass(
                """
                static Error Missing => Error.Validation.MissingField("a");

                    void M()
                    {
                        {|CS0201:[|C.Missing|]|};
                    }
                """
            )
        );

    [Test]
    public async Task Consumed_Error_Not_Reported() =>
        await VerifyAn.VerifyAnalyzerAsync(
            InClass(
                """
                void Use(Error error) { }

                    Error M(List<Error> list)
                    {
                        _ = Error.Validation.MissingField("a");
                        Error e = null;
                        e += Error.Validation.MissingField("a");
                        e = Error.Validation.MissingField("a");
                        Use(Error.Validation.MissingField("a"));
                        list.Add(Error.Validation.MissingField("a"));
                        Error.Validation.MissingField("a").ToString();
                        return Error.Validation.MissingField("a");
                    }
                """
            )
        );

    [Test]
    public async Task User_Type_Named_Error_Not_Reported() =>
        await VerifyAn.VerifyAnalyzerAsync(
            """
            class Error
            {
                public static Error Create() => new Error();
            }

            class C
            {
                void M()
                {
                    Error.Create();
                    new Error();
                }
            }
            """
        );

    [Test]
    public async Task Fix_Returns_The_Error() =>
        await VerifyFix.VerifyCodeFixAsync(
            Guard("""[|Error.Validation.MissingField("name")|];"""),
            Guard("""return Error.Validation.MissingField("name");""")
        );

    [Test]
    public async Task Fix_Returns_The_Error_From_Async_Method() =>
        await VerifyFix.VerifyCodeFixAsync(
            InClass(
                """
                async Task<Result<int>> M(bool bad)
                    {
                        await Task.Yield();
                        if (bad) { [|Error.Validation.MissingField("name")|]; }
                        return 1;
                    }
                """
            ),
            InClass(
                """
                async Task<Result<int>> M(bool bad)
                    {
                        await Task.Yield();
                        if (bad) { return Error.Validation.MissingField("name"); }
                        return 1;
                    }
                """
            )
        );

    [Test]
    public async Task Fix_Preserves_Trivia() =>
        await VerifyFix.VerifyCodeFixAsync(
            Guard(
                """
                // why
                            /* a */ [|Error.Validation.MissingField( "name" )|] /* b */; // c
                """
            ),
            Guard(
                """
                // why
                            /* a */ return Error.Validation.MissingField( "name" ) /* b */; // c
                """
            )
        );

    [Test]
    public async Task Return_Fix_Withheld_In_Void_Method() =>
        await AssertNoFix(
            InClass("""void M() { [|Error.Validation.MissingField("a")|]; }""")
        );

    [Test]
    public async Task Return_Fix_Withheld_In_Finally() =>
        await AssertNoFix(
            InClass(
                """
                Result M()
                    {
                        try { }
                        finally { [|Error.Validation.MissingField("a")|]; }
                        return Result.Success();
                    }
                """
            )
        );

    [Test]
    public async Task Return_Fix_Withheld_In_Iterator() =>
        await AssertNoFix(
            InClass(
                """
                IEnumerable<Result> M()
                    {
                        [|Error.Validation.MissingField("a")|];
                        yield return Result.Success();
                    }
                """
            )
        );

    [Test]
    public async Task Return_Fix_Withheld_Outside_A_Block() =>
        await AssertNoFix(
            InClass(
                """
                Result M(int x)
                    {
                        switch (x)
                        {
                            case 0:
                                [|Error.Validation.MissingField("a")|];
                                break;
                        }

                        return Result.Success();
                    }
                """
            )
        );
}
