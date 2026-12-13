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
                    app.MapGet("/test", [|() => Result.Success()|]);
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
                    app.MapGet("/test", [|() => Result.Success()|]);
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
            Handler(Usings, "[|async () => await GetAsync()|]"),
            Handler(Usings, "async () => (await GetAsync()).ToEndpointResult()")
        );

    [Test]
    public async Task Conditional_Return_Fix_Parenthesizes() =>
        await VerifyFixAsync(
            Handler(
                Usings,
                "[|(bool f) => f ? Result.Success() : Result.Failure(Error.Application.Internal())|]"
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
                    app.MapGet("/t", [|() => Result.Success()|]);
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
    [Arguments("(System.Func<Result>)([|() => Result.Success()|])")]
    [Arguments("[|Result () => Result.Success()|]")]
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
                    app.MapGet("/a", [|() => Result.Success()|]);
                    app.MapGet("/b", [|() => Result.Success()|]);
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
            Location.Create(tree, lambda.Span)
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
}
