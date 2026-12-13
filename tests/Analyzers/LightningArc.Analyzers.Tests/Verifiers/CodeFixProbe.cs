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
    /// <paramref name="source"/>, in registration order. An action without a key is listed by
    /// its title.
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
        where TCodeFix : CodeFixProvider, new() =>
        [
            .. (
                await GetOfferedActionsAsync<TAnalyzer, TCodeFix>(source, excludedReferences)
            ).Select(action => action.EquivalenceKey ?? action.Title),
        ];

    /// <summary>
    /// Returns the actions offered for the first diagnostic of <paramref name="source"/>, in
    /// registration order.
    /// </summary>
    /// <param name="source">The source, optionally containing test markup.</param>
    /// <param name="excludedReferences">Project assemblies to leave out of the compilation.</param>
    /// <param name="rewrite">Replaces the diagnostic before it reaches the provider.</param>
    /// <exception cref="InvalidOperationException">
    /// The source does not compile, or the analyzer reported nothing.
    /// </exception>
    public static async Task<IReadOnlyList<CodeAction>> GetOfferedActionsAsync<
        TAnalyzer,
        TCodeFix
    >(
        string source,
        IEnumerable<Assembly>? excludedReferences = null,
        Func<Diagnostic, Diagnostic>? rewrite = null
    )
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TCodeFix : CodeFixProvider, new()
    {
        using AdhocWorkspace workspace = new();
        (Document document, ImmutableArray<Diagnostic> diagnostics) = await AnalyzeAsync<TAnalyzer>(
            workspace,
            source,
            excludedReferences
        );
        Diagnostic diagnostic = rewrite?.Invoke(diagnostics[0]) ?? diagnostics[0];

        List<CodeAction> actions = [];
        CodeFixContext context = new(
            document,
            diagnostic,
            (CodeAction action, ImmutableArray<Diagnostic> _) => actions.Add(action),
            CancellationToken.None
        );
        await new TCodeFix().RegisterCodeFixesAsync(context);

        return actions;
    }

    /// <summary>
    /// Runs Fix All for <paramref name="scope"/>, triggered on the first diagnostic of
    /// <paramref name="source"/>. The testing library cannot drive the span based scopes, so
    /// the <see cref="FixAllContext"/> is built here.
    /// </summary>
    /// <param name="source">The source, optionally containing test markup.</param>
    /// <param name="equivalenceKey">The equivalence key of the action to apply, if any.</param>
    /// <param name="scope">A scope the provider declares as supported.</param>
    /// <returns>
    /// The fixed source with <c>\n</c> line endings, or <see langword="null"/> when the
    /// provider produces no Fix All action.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The source does not compile, the analyzer reported nothing, or the scope is not
    /// supported.
    /// </exception>
    public static async Task<string?> ApplyFixAllAsync<TAnalyzer, TCodeFix>(
        string source,
        string? equivalenceKey,
        FixAllScope scope
    )
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TCodeFix : CodeFixProvider, new()
    {
        using AdhocWorkspace workspace = new();
        (Document document, ImmutableArray<Diagnostic> diagnostics) = await AnalyzeAsync<TAnalyzer>(
            workspace,
            source,
            excludedReferences: null
        );

        TCodeFix codeFix = new();
        FixAllProvider provider = codeFix.GetFixAllProvider()!;
        if (!provider.GetSupportedFixAllScopes().Contains(scope))
        {
            throw new InvalidOperationException($"{typeof(TCodeFix).Name} does not support {scope}.");
        }

        FixAllContext context = new(
            document,
            diagnostics[0].Location.SourceSpan,
            codeFix,
            scope,
            equivalenceKey,
            codeFix.FixableDiagnosticIds,
            new FixedDiagnostics(diagnostics),
            CancellationToken.None
        );
        CodeAction? action = await provider.GetFixAsync(context);
        if (action == null)
        {
            return null;
        }

        ApplyChangesOperation operation = (
            await action.GetOperationsAsync(CancellationToken.None)
        )
            .OfType<ApplyChangesOperation>()
            .Single();
        SourceText text = await operation
            .ChangedSolution.GetDocument(document.Id)!
            .GetTextAsync(CancellationToken.None);

        return text.ToString().ReplaceLineEndings("\n");
    }

    /// <summary>
    /// The names of the methods of <paramref name="source"/> whose text differs in
    /// <paramref name="fixedCode"/>, comma separated, in declaration order.
    /// </summary>
    /// <param name="source">The source, optionally containing test markup.</param>
    /// <param name="fixedCode">The source after the fix, with the same methods.</param>
    public static string ChangedMethods(string source, string fixedCode)
    {
        TestFileMarkupParser.GetSpans(source, out string code, out ImmutableArray<TextSpan> _);

        static IEnumerable<MethodDeclarationSyntax> Methods(string text) =>
            CSharpSyntaxTree
                .ParseText(text.ReplaceLineEndings("\n"))
                .GetRoot()
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>();

        return string.Join(
            ",",
            Methods(code)
                .Zip(Methods(fixedCode))
                .Where(pair => pair.First.ToString() != pair.Second.ToString())
                .Select(pair => pair.First.Identifier.ValueText)
        );
    }

    private static async Task<(Document, ImmutableArray<Diagnostic>)> AnalyzeAsync<TAnalyzer>(
        AdhocWorkspace workspace,
        string source,
        IEnumerable<Assembly>? excludedReferences
    )
        where TAnalyzer : DiagnosticAnalyzer, new()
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

        return diagnostics.IsEmpty
            ? throw new InvalidOperationException(
                $"{typeof(TAnalyzer).Name} reported no diagnostic for the probed source."
            )
            : (document, [.. diagnostics.OrderBy(d => d.Location.SourceSpan.Start)]);
    }

    private sealed class FixedDiagnostics(ImmutableArray<Diagnostic> diagnostics)
        : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken
        ) => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(
            Document document,
            CancellationToken cancellationToken
        ) => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken
        ) => Task.FromResult<IEnumerable<Diagnostic>>([]);
    }
}
