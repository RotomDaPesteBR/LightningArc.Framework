using LightningArc.Data.Abstractions.Mappers;
using LightningArc.Data.ADO.Repositories;
using LightningArc.Primitives.ValueObjects;
using LightningArc.Results;
using LightningArc.Results.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;

namespace LightningArc.Analyzers.Tests.Verifiers;

/// <summary>
/// The project assemblies referenced by code-fix test compilations.
/// </summary>
internal static class CodeFixReferences
{
    /// <summary>
    /// The assemblies added on top of the .NET reference assemblies.
    /// </summary>
    public static IReadOnlySet<System.Reflection.Assembly> Assemblies { get; } =
        new HashSet<System.Reflection.Assembly>
        {
            typeof(Result).Assembly,
            typeof(Email).Assembly,
            typeof(RepositoryBase).Assembly,
            typeof(IMapper).Assembly,
            typeof(EndpointResult).Assembly,
            typeof(HttpContext).Assembly,
            typeof(Microsoft.AspNetCore.Builder.IApplicationBuilder).Assembly,
            typeof(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder).Assembly,
            typeof(Microsoft.AspNetCore.Routing.RouteData).Assembly,
            typeof(Microsoft.AspNetCore.Mvc.ControllerBase).Assembly,
        };
}

public static class CodeFixVerifier<TAnalyzer, TCodeFix>
    where TAnalyzer : DiagnosticAnalyzer, new()
    where TCodeFix : CodeFixProvider, new()
{
    public static DiagnosticResult Diagnostic() =>
        CSharpCodeFixVerifier<TAnalyzer, TCodeFix, TUnitVerifier>.Diagnostic();

    public static DiagnosticResult Diagnostic(string diagnosticId) =>
        CSharpCodeFixVerifier<TAnalyzer, TCodeFix, TUnitVerifier>.Diagnostic(diagnosticId);

    public static DiagnosticResult Diagnostic(DiagnosticDescriptor descriptor) =>
        CSharpCodeFixVerifier<TAnalyzer, TCodeFix, TUnitVerifier>.Diagnostic(descriptor);

    public static async Task VerifyCodeFixAsync(string source, string fixedSource) =>
        await VerifyCodeFixAsync(source, DiagnosticResult.EmptyDiagnosticResults, fixedSource);

    public static async Task VerifyCodeFixAsync(
        string source,
        DiagnosticResult expected,
        string fixedSource
    ) => await VerifyCodeFixAsync(source, [expected], fixedSource);

    public static async Task VerifyCodeFixAsync(
        string source,
        DiagnosticResult[] expected,
        string fixedSource
    )
    {
        Test test = new() { TestCode = source, FixedCode = fixedSource };

        test.ExpectedDiagnostics.AddRange(expected);
        await test.RunAsync(CancellationToken.None);
    }

    /// <summary>
    /// Verifies the fix over a multi-file project. Files are matched by position.
    /// </summary>
    /// <param name="sources">The original files, optionally containing test markup.</param>
    /// <param name="fixedSources">The files expected after the fix.</param>
    public static async Task VerifyCodeFixAsync(string[] sources, string[] fixedSources)
    {
        Test test = new();

        foreach (string source in sources)
        {
            test.TestState.Sources.Add(source);
        }

        foreach (string fixedSource in fixedSources)
        {
            test.FixedState.Sources.Add(fixedSource);
        }

        await test.RunAsync(CancellationToken.None);
    }

    /// <summary>
    /// Verifies the fix produced by the code action with the given equivalence key.
    /// </summary>
    public static async Task VerifyCodeFixAsync(
        string source,
        string fixedSource,
        string equivalenceKey
    )
    {
        Test test = new()
        {
            TestCode = source,
            FixedCode = fixedSource,
            CodeActionEquivalenceKey = equivalenceKey,
        };

        await test.RunAsync(CancellationToken.None);
    }

    /// <summary>
    /// Verifies the fix produced by the code action at the given registration index.
    /// </summary>
    public static async Task VerifyCodeFixAsync(
        string source,
        string fixedSource,
        int codeActionIndex
    )
    {
        Test test = new()
        {
            TestCode = source,
            FixedCode = fixedSource,
            CodeActionIndex = codeActionIndex,
        };

        await test.RunAsync(CancellationToken.None);
    }

    private class Test : CSharpCodeFixTest<TAnalyzer, TCodeFix, TUnitVerifier>
    {
        public Test()
        {
            ReferenceAssemblies = ReferenceAssemblies.Net.Net100;

            // Add references to the actual project assemblies
            foreach (var assembly in CodeFixReferences.Assemblies)
            {
                TestState.AdditionalReferences.Add(assembly);
            }

            // Show compiler warnings/errors so we know if our stubs/test code is broken
            CompilerDiagnostics = CompilerDiagnostics.Warnings;

            // Suppress XML documentation warnings which are irrelevant for tests
            DisabledDiagnostics.Add("CS1591");
        }

        protected override IEnumerable<DiagnosticAnalyzer> GetDiagnosticAnalyzers()
        {
            yield return new TAnalyzer();
        }

        protected override IEnumerable<CodeFixProvider> GetCodeFixProviders()
        {
            yield return new TCodeFix();
        }
    }
}
