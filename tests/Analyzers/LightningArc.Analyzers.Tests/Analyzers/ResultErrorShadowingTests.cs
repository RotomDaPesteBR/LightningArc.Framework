using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using LightningArc.Results;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.CodeAnalysis.Text;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class ResultErrorShadowingTests
{
    private const string Usings = """
        using LightningArc.Results;
        """;

    [Test]
    public async Task Shadowing_In_IfFailure_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (result.IsFailure)
                    {
                        return [|Error.Validation.InvalidParameter("Shadowed")|];
                    }
                    return Result.Success();
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorShadowingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Propagating_Original_Error_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (result.IsFailure)
                    {
                        return result.Error;
                    }
                    return Result.Success();
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorShadowingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Consuming_Error_Then_Returning_New_One_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (result.IsFailure)
                    {
                        var msg = result.Error.Message;
                        return Error.Validation.InvalidParameter("New Error");
                    }
                    return Result.Success();
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorShadowingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Consuming_Via_MapError_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    return result.MapError(e => Error.Validation.InvalidParameter("Mapped"));
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorShadowingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Consuming_Via_TryGetError_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (result.TryGetError(out var err))
                    {
                        return Error.Validation.InvalidParameter("From TryGet");
                    }
                    return Result.Success();
                }
            }
            """;

        await AnalyzerVerifier<ResultErrorShadowingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Passing_To_Method_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (result.IsFailure)
                    {
                        Log(result.Error);
                        return Error.Validation.InvalidParameter("Logged");
                    }
                    return Result.Success();
                }

                void Log(Error e) {}
            }
            """;

        await AnalyzerVerifier<ResultErrorShadowingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Shadowing_CodeFix_Should_Combine_Guard_Error_With_Plus()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (result.IsFailure)
                    {
                        return [|Error.Validation.InvalidParameter("Shadowed")|];
                    }
                    return Result.Success();
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (result.IsFailure)
                    {
                        return result.Error + Error.Validation.InvalidParameter("Shadowed");
                    }
                    return Result.Success();
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorShadowingAnalyzer,
            ResultErrorShadowingCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Shadowing_CodeFix_With_Negated_Guard_Should_Combine()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (!result.IsSuccess)
                    {
                        return [|Error.Validation.MissingField("id")|];
                    }
                    return Result.Success();
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result)
                {
                    if (!result.IsSuccess)
                    {
                        return result.Error + Error.Validation.MissingField("id");
                    }
                    return Result.Success();
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorShadowingAnalyzer,
            ResultErrorShadowingCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Nested_Guards_Report_One_Diagnostic_Per_Unconsumed_Guard()
    {
        // The analyzer reports one diagnostic per unconsumed guard on the
        // same return expression (outer `a`, then inner `b`).
        const string code = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result a, Result b)
                {
                    if (a.IsFailure)
                    {
                        if (b.IsFailure)
                        {
                            return Error.Validation.InvalidParameter("Shadowed");
                        }
                    }
                    return Result.Success();
                }
            }
            """;

        DiagnosticResult a = AnalyzerVerifier<ResultErrorShadowingAnalyzer>
            .Diagnostic("LARC005")
            .WithSpan(11, 24, 11, 69)
            .WithArguments("a");
        DiagnosticResult b = AnalyzerVerifier<ResultErrorShadowingAnalyzer>
            .Diagnostic("LARC005")
            .WithSpan(11, 24, 11, 69)
            .WithArguments("b");

        await AnalyzerVerifier<ResultErrorShadowingAnalyzer>.VerifyAnalyzerAsync(code, a, b);
    }

    [Test]
    public async Task Shadowing_CodeFix_With_Nested_Guards_Should_Combine_Left_Associatively()
    {
        // Pin: with several active failure guards the fix chains every
        // unconsumed guard left-associatively, innermost first
        // (`b.Error + a.Error + <newError>`), rather than restricting the
        // fix to a single guard. Driven directly: the analyzer reports two
        // same-span diagnostics here, which the code-fix harness cannot
        // express.
        const string source = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result a, Result b)
                {
                    if (a.IsFailure)
                    {
                        if (b.IsFailure)
                        {
                            return Error.Validation.InvalidParameter("Shadowed");
                        }
                    }
                    return Result.Success();
                }
            }
            """;

        const string expectedFixed = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result a, Result b)
                {
                    if (a.IsFailure)
                    {
                        if (b.IsFailure)
                        {
                            return b.Error + a.Error + Error.Validation.InvalidParameter("Shadowed");
                        }
                    }
                    return Result.Success();
                }
            }
            """;

        await Assert.That(await ApplyFixAsync(source)).IsEqualTo(expectedFixed);
    }

    private static async Task<string> ApplyFixAsync(string source)
    {
        ImmutableArray<MetadataReference> frameworkReferences =
            await ReferenceAssemblies.Net.Net100.ResolveAsync(
                LanguageNames.CSharp,
                CancellationToken.None
            );

        using AdhocWorkspace workspace = new();
        var project = workspace
            .AddProject("Pins", LanguageNames.CSharp)
            .AddMetadataReferences(frameworkReferences)
            .AddMetadataReference(
                MetadataReference.CreateFromFile(typeof(Result).Assembly.Location)
            );
        Document document = project.AddDocument("Pin.cs", source);

        SyntaxTree? tree = await document.GetSyntaxTreeAsync(CancellationToken.None);
        await Assert.That(tree).IsNotNull();

        var root = await tree!.GetRootAsync(CancellationToken.None);
        var ret = root.DescendantNodes().OfType<ReturnStatementSyntax>().First(r =>
            r.Expression?.ToString().Contains("Shadowed") == true
        );

        Diagnostic diagnostic = Diagnostic.Create(
            ResultErrorShadowingAnalyzer.Rule,
            Location.Create(tree, ret.Expression!.Span)
        );

        CodeAction? action = null;
        var context = new CodeFixContext(
            document,
            diagnostic,
            (a, diagnostics) => action = a,
            CancellationToken.None
        );

        await new ResultErrorShadowingCodeFixProvider().RegisterCodeFixesAsync(context);
        await Assert.That(action).IsNotNull();

        var operations = await action!.GetOperationsAsync(CancellationToken.None);
        var applyChanges = operations.OfType<ApplyChangesOperation>().Single();
        Document fixedDocument = applyChanges.ChangedSolution.GetDocument(document.Id)!;
        var text = await fixedDocument.GetTextAsync(CancellationToken.None);
        return text.ToString();
    }

    [Test]
    public async Task Fix_Parenthesizes_Conditional_Return()
    {
        // Driven directly: the analyzer only reports invocations and object creations,
        // so no diagnostic reaches a conditional return through the harness.
        const string source = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result, bool flag)
                {
                    if (result.IsFailure)
                    {
                        return flag ? Error.Validation.MissingField("Shadowed") : Error.Validation.MissingField("b");
                    }
                    return Result.Success();
                }
            }
            """;

        const string expectedFixed = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result, bool flag)
                {
                    if (result.IsFailure)
                    {
                        return result.Error + (flag ? Error.Validation.MissingField("Shadowed") : Error.Validation.MissingField("b"));
                    }
                    return Result.Success();
                }
            }
            """;

        await Assert.That(await ApplyFixAsync(source)).IsEqualTo(expectedFixed);
    }

    [Test]
    public async Task Fix_Rewrites_Result_Failure_Argument()
    {
        await VerifyFailureArgumentFixAsync(
            "Error.Application.Internal()",
            "result.Error + Error.Application.Internal()"
        );
    }

    [Test]
    [Arguments(
        "flag ? Error.Application.Internal() : other",
        "result.Error + (flag ? Error.Application.Internal() : other)"
    )]
    [Arguments(
        "other ?? Error.Application.Internal()",
        "result.Error + (other ?? Error.Application.Internal())"
    )]
    [Arguments("boxed as Error", "result.Error + (boxed as Error)")]
    [Arguments("(Error)boxed", "result.Error + ((Error)boxed)")]
    [Arguments(
        "flag switch { true => other, _ => Error.Application.Internal() }",
        "result.Error + (flag switch { true => other, _ => Error.Application.Internal() })"
    )]
    public async Task Fix_Parenthesizes_Result_Failure_Argument(
        string argument,
        string fixedArgument
    )
    {
        await VerifyFailureArgumentFixAsync(argument, fixedArgument);
    }

    [Test]
    public async Task Fix_Is_Withheld_For_Target_Typed_Result_Failure_Argument()
    {
        // A target-typed conditional has no type as an operand of `+`.
        const string source = $$"""
            {{Usings}}

            class Program
            {
                Result Main(Result result, bool flag)
                {
                    if (result.IsFailure)
                    {
                        return Result.Failure(flag ? default : null);
                    }
                    return Result.Success();
                }
            }
            """;

        await Assert.That(await GetOfferedKeysAsync(source)).IsEmpty();
    }

    [Test]
    public async Task Fix_Is_Withheld_When_Return_Type_Does_Not_Accept_Error()
    {
        // `+` yields `Error`, which does not convert back to a derived error type.
        const string source = $$"""
            {{Usings}}

            class Program
            {
                AggregateError Main(Result result)
                {
                    if (result.IsFailure)
                    {
                        return Create();
                    }
                    return null;
                }

                AggregateError Create() => null;
            }
            """;

        await Assert.That(await GetOfferedKeysAsync(source)).IsEmpty();
    }

    [Test]
    [Arguments("result.IsFailure")]
    [Arguments("!result.IsSuccess")]
    public async Task Else_Branch_Of_Failure_Guard_Should_Not_Report_Diagnostic(string condition)
    {
        await VerifyNoDiagnosticAsync(
            $$"""
                if ({{condition}})
                {
                    return Result.Success();
                }
                else
                {
                    return Error.Application.Internal();
                }
            """
        );
    }

    [Test]
    [Arguments("result.IsSuccess")]
    [Arguments("!result.IsFailure")]
    public async Task Then_Branch_Of_Success_Check_Should_Not_Report_Diagnostic(string condition)
    {
        await VerifyNoDiagnosticAsync(
            $$"""
                if ({{condition}})
                {
                    return Error.Application.Internal();
                }
                return Result.Success();
            """
        );
    }

    [Test]
    public async Task Fix_In_Else_Branch_Uses_Only_The_Real_Guard()
    {
        const string template = """
            using LightningArc.Results;

            class Program
            {
                Result Main(Result a, Result b)
                {
                    if (a.IsFailure)
                    {
                        if (b.IsFailure)
                        {
                            return b.Error;
                        }
                        else
                        {
                            return RETURNED;
                        }
                    }
                    return Result.Success();
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorShadowingAnalyzer,
            ResultErrorShadowingCodeFixProvider
        >.VerifyCodeFixAsync(
            template.Replace("RETURNED", "[|Error.Application.Internal()|]"),
            template.Replace("RETURNED", "a.Error + Error.Application.Internal()")
        );
    }

    [Test]
    [Arguments("other.Last")]
    [Arguments("this.Last")]
    [Arguments("other.Inner.Last")]
    public async Task Fix_Reuses_Guard_Receiver_Expression(string receiver)
    {
        const string template = """
            using LightningArc.Results;

            class Holder
            {
                public Result Last { get; set; }
                public Holder Inner { get; set; }
            }

            class Program
            {
                Result Last { get; set; }

                Result Main(Holder other)
                {
                    if (RECEIVER.IsFailure)
                    {
                        return RETURNED;
                    }
                    return Result.Success();
                }
            }
            """;
        string source = template.Replace("RECEIVER", receiver);

        await CodeFixVerifier<
            ResultErrorShadowingAnalyzer,
            ResultErrorShadowingCodeFixProvider
        >.VerifyCodeFixAsync(
            source.Replace("RETURNED", "[|Error.Application.Internal()|]"),
            source.Replace("RETURNED", $"{receiver}.Error + Error.Application.Internal()")
        );
    }

    [Test]
    [Arguments("Load()")]
    [Arguments("Load().Self")]
    [Arguments("items[0]")]
    public async Task Fix_Is_Withheld_When_Guard_Receiver_Cannot_Be_Repeated(string receiver)
    {
        string source = $$"""
            using LightningArc.Results;
            using System.Collections.Generic;

            class Holder
            {
                public Result Self;
                public bool IsFailure => true;
                public Error Error => null;
            }

            class Program
            {
                Holder Load() => null;

                Result Main(List<Holder> items)
                {
                    if ({{receiver}}.IsFailure)
                    {
                        return Error.Application.Internal();
                    }
                    return Result.Success();
                }
            }
            """;

        await Assert.That(await GetOfferedKeysAsync(source)).IsEmpty();
    }

    [Test]
    public async Task Fix_Rewrites_Generic_Result_Failure_Argument()
    {
        const string template = """
            using LightningArc.Results;

            class Program
            {
                Result<int> Main(Result result, bool flag, Error other)
                {
                    if (result.IsFailure)
                    {
                        return RETURNED;
                    }
                    return 1;
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorShadowingAnalyzer,
            ResultErrorShadowingCodeFixProvider
        >.VerifyCodeFixAsync(
            template.Replace(
                "RETURNED",
                "[|Result<int>.Failure(flag ? Error.Application.Internal() : other)|]"
            ),
            template.Replace(
                "RETURNED",
                "Result<int>.Failure(result.Error + (flag ? Error.Application.Internal() : other))"
            )
        );
    }

    private static Task VerifyNoDiagnosticAsync(string body)
    {
        const string template = """
            using LightningArc.Results;

            class Program
            {
                Result Main(Result result)
                {
            BODY
                }
            }
            """;

        return AnalyzerVerifier<ResultErrorShadowingAnalyzer>.VerifyAnalyzerAsync(
            template.Replace("BODY", body)
        );
    }

    [Test]
    [Arguments("r = Retry();")]
    [Arguments("Refresh(out r);")]
    [Arguments("Touch(ref r);")]
    [Arguments("(r, _) = (Retry(), 1);")]
    [Arguments("other.Last = Retry();", "other.Last")]
    [Arguments("other = new Holder();", "other.Last")]
    [Arguments("Refresh(out other.Inner.Last);", "other.Inner.Last")]
    [Arguments("other.Inner = new Holder();", "other.Inner.Last")]
    public async Task Fix_Is_Withheld_When_Guard_Receiver_Is_Written_Before_Return(
        string write,
        string receiver = "r"
    )
    {
        string source = WriteSource(
            receiver,
            $$"""
                        {{write}}
                        return Error.Application.Internal();
            """
        );

        await Assert.That(await GetOfferedKeysAsync(source)).IsEmpty();
    }

    [Test]
    public async Task Fix_Is_Withheld_When_Guard_Receiver_Is_Written_In_A_Loop_Around_The_Return()
    {
        // The write follows the return in the text but precedes it on the next iteration.
        string source = WriteSource(
            "r",
            """
                        for (int i = 0; i < 2; i++)
                        {
                            if (i == 1)
                                return Error.Application.Internal();
                            r = Retry();
                        }
            """
        );

        await Assert.That(await GetOfferedKeysAsync(source)).IsEmpty();
    }

    [Test]
    [Arguments("var copy = r;", "")]
    [Arguments("Read(in r);", "")]
    [Arguments("", "r = Retry();")]
    public async Task Fix_Is_Offered_When_Guard_Receiver_Is_Not_Written_Before_Return(
        string before,
        string after
    )
    {
        string source = WriteSource(
            "r",
            $$"""
                        {{before}}
                        if (other == null)
                            return Error.Application.Internal();
                        {{after}}
            """
        );

        await Assert.That(await GetOfferedKeysAsync(source)).Count().IsEqualTo(1);
    }

    private static string WriteSource(string receiver, string body)
    {
        const string template = """
            using LightningArc.Results;

            class Holder
            {
                public Result Last;
                public Holder Inner;
            }

            class Program
            {
                Result Retry() => Result.Success();
                void Refresh(out Result value) => value = Result.Success();
                void Touch(ref Result value) { }
                void Read(in Result value) { }

                Result Main(Result r, Holder other)
                {
                    if (RECEIVER.IsFailure)
                    {
            BODY
                    }
                    return Result.Success();
                }
            }
            """;

        return template.Replace("RECEIVER", receiver).Replace("BODY", body);
    }

    private static Task<IReadOnlyList<string>> GetOfferedKeysAsync(string source) =>
        CodeFixProbe.GetOfferedKeysAsync<
            ResultErrorShadowingAnalyzer,
            ResultErrorShadowingCodeFixProvider
        >(source);

    private static async Task VerifyFailureArgumentFixAsync(
        string argument,
        string fixedArgument
    )
    {
        const string template = """
            using LightningArc.Results;

            class Program
            {
                Result Main(Result result, bool flag, Error other, object boxed)
                {
                    if (result.IsFailure)
                    {
                        return Result.Failure(ARGUMENT);
                    }
                    return Result.Success();
                }
            }
            """;

        await CodeFixVerifier<
            ResultErrorShadowingAnalyzer,
            ResultErrorShadowingCodeFixProvider
        >.VerifyCodeFixAsync(
            template.Replace("Result.Failure(ARGUMENT)", $"[|Result.Failure({argument})|]"),
            template.Replace("ARGUMENT", fixedArgument)
        );
    }
}
