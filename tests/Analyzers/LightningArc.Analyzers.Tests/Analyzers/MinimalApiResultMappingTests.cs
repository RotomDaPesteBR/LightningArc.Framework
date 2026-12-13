using System.Linq;
using System.Threading;
using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using LightningArc.Results.AspNetCore;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.CodeAnalysis.Text;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class MinimalApiResultMappingTests
{
    private const string Usings = """
        using LightningArc.Results;
        using LightningArc.Results.AspNetCore;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Routing;
        """;

    [Test]
    public async Task MapGet_Returning_Raw_Result_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/test", () [|=>|] Result.Success());
                }
            }
            """;

        await AnalyzerVerifier<MinimalApiResultMappingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task MapPost_Returning_Result_With_ToEndpointResult_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapPost("/test", () => Result.Success().ToEndpointResult());
                }
            }
            """;

        await AnalyzerVerifier<MinimalApiResultMappingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Controller_Returning_Raw_Result_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}
            using Microsoft.AspNetCore.Mvc;

            class MyController : ControllerBase
            {
                [HttpGet]
                public Result Get() => Result.Success();
            }
            """;

        // MVC is handled by implicit conversion, so LARC060 should not trigger here
        await AnalyzerVerifier<MinimalApiResultMappingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task MapGet_Returning_Other_Type_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/test", () => "hello");
                }
            }
            """;

        await AnalyzerVerifier<MinimalApiResultMappingAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task MapGet_Raw_Result_CodeFix_Should_Append_ToEndpointResult()
    {
        const string code = $$"""
            {{Usings}}

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/test", () [|=>|] Result.Success());
                }
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/test", () => Result.Success().ToEndpointResult());
                }
            }
            """;

        await CodeFixVerifier<
            MinimalApiResultMappingAnalyzer,
            MinimalApiResultMappingCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task MapPost_Block_Lambda_CodeFix_Should_Append_To_Each_Return()
    {
        // Block-bodied lambdas never carry an inferable Result delegate return
        // type, so the analyzer cannot flag them — pin the provider's per-return
        // rewrite by driving it directly with a diagnostic on the lambda.
        const string source = """
            using LightningArc.Results;
            using LightningArc.Results.AspNetCore;
            using Microsoft.AspNetCore.Routing;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/test", (int id) =>
                    {
                        if (id > 0)
                        {
                            return Result.Success();
                        }
                        return Result.Failure(Error.Validation.InvalidParameter("id"));
                    });
                }
            }
            """;

        const string expectedFixed = """
            using LightningArc.Results;
            using LightningArc.Results.AspNetCore;
            using Microsoft.AspNetCore.Routing;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/test", (int id) =>
                    {
                        if (id > 0)
                        {
                            return Result.Success().ToEndpointResult();
                        }
                        return Result.Failure(Error.Validation.InvalidParameter("id")).ToEndpointResult();
                    });
                }
            }
            """;

        await Assert.That(await ApplyFixAsync(source)).IsEqualTo(expectedFixed);
    }

    [Test]
    public async Task MapGet_Block_Lambda_With_Local_Function_CodeFix_Should_Leave_Local_Returns_Untouched()
    {
        // Pin: a `return` inside a local function declared in the handler
        // belongs to the local function, not the handler lambda — only the
        // handler's own returns get `.ToEndpointResult()`.
        const string source = """
            using LightningArc.Results;
            using LightningArc.Results.AspNetCore;
            using Microsoft.AspNetCore.Routing;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/test", () =>
                    {
                        int Helper() { return 42; }
                        return Result.Success();
                    });
                }
            }
            """;

        const string expectedFixed = """
            using LightningArc.Results;
            using LightningArc.Results.AspNetCore;
            using Microsoft.AspNetCore.Routing;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/test", () =>
                    {
                        int Helper() { return 42; }
                        return Result.Success().ToEndpointResult();
                    });
                }
            }
            """;

        await Assert.That(await ApplyFixAsync(source)).IsEqualTo(expectedFixed);
    }

    private static string Handler(string usings, string lambda) =>
        $$"""
            {{usings}}
            using System.Threading.Tasks;

            class Program
            {
                static Task<Result> GetAsync() => Task.FromResult(Result.Success());

                static Result Get() => Result.Success();

                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/t", {{lambda}});
                }
            }
            """;

    private static Task VerifyFixAsync(string code, string fixedCode) =>
        CodeFixVerifier<
            MinimalApiResultMappingAnalyzer,
            MinimalApiResultMappingCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);

    [Test]
    public async Task Async_Await_Lambda_Fix_Parenthesizes() =>
        await VerifyFixAsync(
            Handler(Usings, "async () [|=>|] await GetAsync()"),
            Handler(Usings, "async () => (await GetAsync()).ToEndpointResult()")
        );

    [Test]
    public async Task Conditional_Return_Fix_Parenthesizes() =>
        await VerifyFixAsync(
            Handler(
                Usings,
                "(bool f) [|=>|] f ? Result.Success() : Result.Failure(Error.Application.Internal())"
            ),
            Handler(
                Usings,
                "(bool f) => (f ? Result.Success() : Result.Failure(Error.Application.Internal())).ToEndpointResult()"
            )
        );

    [Test]
    public async Task Fix_Adds_Using_When_Missing()
    {
        const string code = """
            using LightningArc.Results;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/t", () [|=>|] Result.Success());
                }
            }
            """;

        const string fixedCode = """
            using LightningArc.Results;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;
            using LightningArc.Results.AspNetCore;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/t", () => Result.Success().ToEndpointResult());
                }
            }
            """;

        await VerifyFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Fix_Not_Offered_Without_AspNetCore_Reference()
    {
        const string code = """
            using LightningArc.Results;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/t", () => Result.Success());
                }
            }
            """;

        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            MinimalApiResultMappingAnalyzer,
            MinimalApiResultMappingCodeFixProvider
        >(code, excludedReferences: [typeof(EndpointResult).Assembly]);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("(System.Func<Result>)(() [|=>|] Result.Success())")]
    [Arguments("Result () [|=>|] Result.Success()")]
    public async Task Fix_Not_Offered_When_Lambda_Cannot_Be_Rewritten(string lambda)
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            MinimalApiResultMappingAnalyzer,
            MinimalApiResultMappingCodeFixProvider
        >(Handler(Usings, lambda));

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task FixAll_Adds_The_Using_Once()
    {
        const string code = """
            using LightningArc.Results;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/a", () [|=>|] Result.Success());
                    app.MapGet("/b", () [|=>|] Result.Success());
                }
            }
            """;

        const string fixedCode = """
            using LightningArc.Results;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;
            using LightningArc.Results.AspNetCore;

            class Program
            {
                void Main(IEndpointRouteBuilder app)
                {
                    app.MapGet("/a", () => Result.Success().ToEndpointResult());
                    app.MapGet("/b", () => Result.Success().ToEndpointResult());
                }
            }
            """;

        await VerifyFixAsync(code, fixedCode);
    }

    // Block lambdas are never flagged, so these drive the provider directly.
    [Test]
    [Arguments("return Result.Success(1); return Result.Success();")]
    [Arguments("return Result.Success(); return default;")]
    [Arguments("return new(); return Result.Success();")]
    public async Task Block_Lambda_Fix_Not_Offered_When_Returns_Cannot_All_Be_Mapped(
        string body
    )
    {
        string source = Handler(Usings, $$"""(bool f) => { if (f) { {{body}} } return Result.Success(); }""");

        var (_, action) = await GetActionAsync(source);

        await Assert.That(action).IsNull();
    }

    private static Task<System.Collections.Generic.IReadOnlyList<string>> OfferedKeysAsync(
        string source
    ) =>
        CodeFixProbe.GetOfferedKeysAsync<
            MinimalApiResultMappingAnalyzer,
            MinimalApiResultMappingCodeFixProvider
        >(source);

    private static Task VerifyNoDiagnosticAsync(string code) =>
        AnalyzerVerifier<MinimalApiResultMappingAnalyzer>.VerifyAnalyzerAsync(code);

    [Test]
    public async Task Task_Result_Lambda_Reports() =>
        await AnalyzerVerifier<MinimalApiResultMappingAnalyzer>.VerifyAnalyzerAsync(
            Handler(Usings, "() [|=>|] GetAsync()")
        );

    [Test]
    [Arguments("() [|=>|] GetAsync()", "async () => (await GetAsync()).ToEndpointResult()")]
    [Arguments(
        "() [|=>|] { return GetAsync(); }",
        "async () => { return (await GetAsync()).ToEndpointResult(); }"
    )]
    [Arguments(
        "(int id) [|=>|] GetAsync()",
        "async (int id) => (await GetAsync()).ToEndpointResult()"
    )]
    [Arguments(
        "static () [|=>|] GetAsync()",
        "static async () => (await GetAsync()).ToEndpointResult()"
    )]
    [Arguments(
        "() [|=>|] new ValueTask<Result>(Result.Success())",
        "async () => (await new ValueTask<Result>(Result.Success())).ToEndpointResult()"
    )]
    [Arguments(
        "() [|=>|] Task.FromResult(Result.Success(1))",
        "async () => (await Task.FromResult(Result.Success(1))).ToEndpointResult()"
    )]
    [Arguments(
        "(bool f) [|=>|] f ? GetAsync() : GetAsync()",
        "async (bool f) => (await (f ? GetAsync() : GetAsync())).ToEndpointResult()"
    )]
    [Arguments(
        "(bool f) [|=>|] { if (f) { return GetAsync(); } return GetAsync(); }",
        "async (bool f) => { if (f) { return (await GetAsync()).ToEndpointResult(); } return (await GetAsync()).ToEndpointResult(); }"
    )]
    [Arguments(
        "async () [|=>|] { return await GetAsync(); }",
        "async () => { return (await GetAsync()).ToEndpointResult(); }"
    )]
    [Arguments(
        "() [|=>|] { return Result.Success(); }",
        "() => { return Result.Success().ToEndpointResult(); }"
    )]
    public async Task Task_Result_Fix(string lambda, string fixedLambda) =>
        await VerifyFixAsync(Handler(Usings, lambda), Handler(Usings, fixedLambda));

    [Test]
    public async Task FixAll_Adds_Async_To_Each_Multiline_Lambda() =>
        await VerifyFixAsync(
            Handler(Usings, "() [|=>|] GetAsync());\n        app.MapGet(\"/b\",\n            () [|=>|] GetAsync()"),
            Handler(Usings, "async () => (await GetAsync()).ToEndpointResult());\n        app.MapGet(\"/b\",\n            async () => (await GetAsync()).ToEndpointResult()")
        );

    [Test]
    [Arguments("() [|=>|] { try { return GetAsync(); } finally { } }")]
    [Arguments(
        "() [|=>|] { using var s = new System.IO.MemoryStream(); return GetAsync(); }"
    )]
    [Arguments(
        "() [|=>|] { using (new System.IO.MemoryStream()) { return GetAsync(); } }"
    )]
    [Arguments("() [|=>|] { lock (new object()) { return GetAsync(); } }")]
    [Arguments("() [|=>|] { foreach (var x in new[] { 1 }) return GetAsync(); return GetAsync(); }")]
    [Arguments("(ref int i) [|=>|] GetAsync()")]
    [Arguments("(System.Func<Task<Result>>)(() [|=>|] GetAsync())")]
    [Arguments("async (Microsoft.AspNetCore.Http.HttpContext c) [|=>|] c.Response.HasStarted ? Result.Success() : await GetAsync()")]
    public async Task Task_Result_Fix_Not_Offered(string lambda) =>
        await Assert.That(await OfferedKeysAsync(Handler(Usings, lambda))).IsEmpty();

    // The RequestDelegate overload discards the returned task, so nothing is serialized.
    [Test]
    [Arguments("(Microsoft.AspNetCore.Http.HttpContext c) => GetAsync()")]
    [Arguments("async (Microsoft.AspNetCore.Http.HttpContext c) => await GetAsync()")]
    public async Task RequestDelegate_Handler_Does_Not_Report(string lambda) =>
        await VerifyNoDiagnosticAsync(Handler(Usings, lambda));

    [Test]
    public async Task Lambda_Nested_In_Handler_Body_Does_Not_Report() =>
        await VerifyNoDiagnosticAsync(
            Handler(
                Usings,
                "() => { System.Func<Result> f = () => Result.Success(); return f().ToEndpointResult(); }"
            )
        );

    [Test]
    [Arguments("[|Get|]")]
    [Arguments("[|GetAsync|]")]
    [Arguments("[|Program.Get|]")]
    public async Task Method_Group_Reports_Without_Fix(string handler)
    {
        string code = Handler(Usings, handler);

        await AnalyzerVerifier<MinimalApiResultMappingAnalyzer>.VerifyAnalyzerAsync(code);
        await Assert.That(await OfferedKeysAsync(code)).IsEmpty();
    }

    [Test]
    public async Task Method_Group_Inside_A_Lambda_Does_Not_Rewrite_The_Outer_Lambda()
    {
        string code = Handler(Usings, "Get")
            .Replace(
                "app.MapGet(\"/t\", Get);",
                "System.Func<Result> f = () => { app.MapGet(\"/t\", [|Get|]); return Result.Success(); };"
            );

        await Assert.That(await OfferedKeysAsync(code)).IsEmpty();
    }

    private static async Task<string> ApplyFixAsync(string source)
    {
        var (document, action) = await GetActionAsync(source);
        await Assert.That(action).IsNotNull();

        var operations = await action!.GetOperationsAsync(CancellationToken.None);
        var applyChanges = operations.OfType<ApplyChangesOperation>().Single();
        Document fixedDocument = applyChanges.ChangedSolution.GetDocument(document.Id)!;
        var text = await fixedDocument.GetTextAsync(CancellationToken.None);
        return text.ToString();
    }

    private static async Task<(Document, CodeAction?)> GetActionAsync(
        string source
    )
    {
        var frameworkReferences = await ReferenceAssemblies.Net.Net100.ResolveAsync(
            LanguageNames.CSharp,
            CancellationToken.None
        );

        using AdhocWorkspace workspace = new();
        Document document = workspace
            .AddProject("Fixes", LanguageNames.CSharp)
            .AddMetadataReferences(frameworkReferences)
            .AddMetadataReferences(
                CodeFixReferences.Assemblies.Select(a =>
                    MetadataReference.CreateFromFile(a.Location)
                )
            )
            .AddDocument("Fix.cs", source);

        SyntaxTree? tree = await document.GetSyntaxTreeAsync(CancellationToken.None);
        await Assert.That(tree).IsNotNull();

        var root = await tree!.GetRootAsync(CancellationToken.None);
        var lambda = root.DescendantNodes()
            .OfType<LambdaExpressionSyntax>()
            .First();

        Diagnostic diagnostic = Diagnostic.Create(
            MinimalApiResultMappingAnalyzer.Rule,
            lambda.ArrowToken.GetLocation(),
            additionalLocations: [lambda.GetLocation()]
        );

        CodeAction? action = null;
        var context = new CodeFixContext(
            document,
            diagnostic,
            (a, diagnostics) => action = a,
            CancellationToken.None
        );

        await new MinimalApiResultMappingCodeFixProvider().RegisterCodeFixesAsync(context);

        return (document, action);
    }

    [Test]
    public async Task Multiline_Lambda_Diagnostic_Marks_Only_The_Arrow()
    {
        await AnalyzerVerifier<MinimalApiResultMappingAnalyzer>.VerifyAnalyzerAsync(
            Handler(
                Usings,
                """
                (bool flag) [|=>|]
                {
                    if (flag)
                    {
                        return Result.Success();
                    }

                    return Result.Success();
                }
                """
            )
        );
    }
}
