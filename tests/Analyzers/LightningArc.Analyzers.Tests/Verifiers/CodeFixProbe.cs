using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.CodeAnalysis.Text;

namespace LightningArc.Analyzers.Tests.Verifiers;

/// <summary>
/// Inspects which code actions a provider offers, for "not offered" assertions.
/// </summary>
public static class CodeFixProbe
{
    /// <summary>
    /// Returns the equivalence keys of the actions offered for the first diagnostic of
    /// <paramref name="source"/>, in registration order.
    /// </summary>
    /// <param name="source">The source, optionally containing test markup.</param>
    /// <param name="excludedReferences">Project assemblies to leave out of the compilation.</param>
    /// <exception cref="InvalidOperationException">
    /// The source does not compile, or the analyzer reported nothing.
    /// </exception>
    public static async Task<IReadOnlyList<string>> GetOfferedKeysAsync<TAnalyzer, TCodeFix>(
        string source,
        IEnumerable<Assembly>? excludedReferences = null
    )
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TCodeFix : CodeFixProvider, new()
    {
        TestFileMarkupParser.GetSpans(source, out string code, out ImmutableArray<TextSpan> _);

        ImmutableArray<MetadataReference> frameworkReferences =
            await ReferenceAssemblies.Net.Net100.ResolveAsync(
                LanguageNames.CSharp,
                CancellationToken.None
            );

        // Top-level statements only compile in an application.
        OutputKind outputKind = CSharpSyntaxTree
            .ParseText(code)
            .GetRoot()
            .ChildNodes()
            .OfType<GlobalStatementSyntax>()
            .Any()
            ? OutputKind.ConsoleApplication
            : OutputKind.DynamicallyLinkedLibrary;

        using AdhocWorkspace workspace = new();
        Project project = workspace
            .AddProject("Probe", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(outputKind))
            .AddMetadataReferences(frameworkReferences)
            .AddMetadataReferences(
                CodeFixReferences
                    .Assemblies.Except(excludedReferences ?? [])
                    .Select(a => MetadataReference.CreateFromFile(a.Location))
            );
        Document document = project.AddDocument("Probe.cs", code);

        Compilation compilation = (
            await document.Project.GetCompilationAsync(CancellationToken.None)
        )!;

        // A broken fixture would let a "not offered" assertion pass vacuously.
        List<Diagnostic> errors = compilation
            .GetDiagnostics(CancellationToken.None)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "The probed source does not compile:\n" + string.Join("\n", errors)
            );
        }

        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers([new TAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None);

        Diagnostic diagnostic = diagnostics
            .OrderBy(d => d.Location.SourceSpan.Start)
            .FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"{typeof(TAnalyzer).Name} reported no diagnostic for the probed source."
            );

        List<string> keys = [];
        CodeFixContext context = new(
            document,
            diagnostic,
            (CodeAction action, ImmutableArray<Diagnostic> _) => keys.Add(action.EquivalenceKey!),
            CancellationToken.None
        );
        await new TCodeFix().RegisterCodeFixesAsync(context);

        return keys;
    }
}
