using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC041 - adds the missing <c>Transaction</c> argument, named after the target's
/// transaction parameter, to a database operation call made from a <c>RepositoryBase</c>-derived
/// type. The fix is not offered when the resulting call would not compile or would change meaning.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RepositoryTransactionCodeFixProvider))]
[Shared]
public class RepositoryTransactionCodeFixProvider : CodeFixProvider
{
    private const string _title = "Pass Transaction to this call";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [RepositoryTransactionAnalyzer.DiagnosticId];

    public sealed override FixAllProvider GetFixAllProvider() =>
        WellKnownFixAllProviders.BatchFixer;

    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (root == null)
        {
            return;
        }

        // Diagnostic location is the whole invocation's span here, same as LARC040 — FindNode
        // resolves directly to the InvocationExpressionSyntax.
        TextSpan diagnosticSpan = context.Diagnostics[0].Location.SourceSpan;
        SyntaxNode? node = root.FindNode(diagnosticSpan, getInnermostNodeForTie: true);

        InvocationExpressionSyntax? invocation =
            node as InvocationExpressionSyntax
            ?? node?.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();

        if (invocation == null)
        {
            return;
        }

        Document? newDocument = await TransactionPassing
            .TryPassTransactionAsync(context.Document, [invocation], context.CancellationToken)
            .ConfigureAwait(false);
        if (newDocument == null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _title,
                createChangedDocument: _ => Task.FromResult(newDocument),
                equivalenceKey: nameof(RepositoryTransactionCodeFixProvider)
            ),
            context.Diagnostics[0]
        );
    }

    /// <summary>
    /// Appends <c>&lt;parameter name&gt;: Transaction</c> to <paramref name="invocation"/>.
    /// </summary>
    /// <param name="invocation">The call to change.</param>
    /// <param name="parameter">The transaction parameter of the called method.</param>
    internal static InvocationExpressionSyntax AddTransactionArgument(
        InvocationExpressionSyntax invocation,
        IParameterSymbol parameter
    )
    {
        string name =
            SyntaxFacts.GetKeywordKind(parameter.Name) == SyntaxKind.None
                ? parameter.Name
                : "@" + parameter.Name;

        // Appended as a named argument — safe regardless of the target method's actual
        // parameter order, since named arguments don't need to match positional order.
        ArgumentSyntax transactionArgument = Argument(IdentifierName("Transaction"))
            .WithNameColon(NameColon(IdentifierName(name)));

        return invocation.WithArgumentList(
            invocation
                .ArgumentList.AddArguments(transactionArgument)
                .WithAdditionalAnnotations(Formatter.Annotation)
        );
    }
}
