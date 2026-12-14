using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Compile checks the code fix providers run before offering a rewrite.
/// </summary>
internal static class RewriteValidation
{
    /// <summary>
    /// Whether <paramref name="changed"/> has no more semantic errors than
    /// <paramref name="original"/>. Errors the document already had do not count against the
    /// rewrite.
    /// </summary>
    /// <param name="original">The document before the rewrite.</param>
    /// <param name="changed">The rewritten document.</param>
    /// <param name="cancellationToken">Cancels the compilation.</param>
    public static async Task<bool> AddsNoErrorsAsync(
        Document original,
        Document changed,
        CancellationToken cancellationToken
    ) =>
        await ErrorCountAsync(changed, cancellationToken).ConfigureAwait(false)
        <= await ErrorCountAsync(original, cancellationToken).ConfigureAwait(false);

    private static async Task<int> ErrorCountAsync(
        Document document,
        CancellationToken cancellationToken
    )
    {
        SemanticModel model = (
            await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false)
        )!;

        return model
            .GetDiagnostics(cancellationToken: cancellationToken)
            .Count(d => d.Severity == DiagnosticSeverity.Error);
    }
}
