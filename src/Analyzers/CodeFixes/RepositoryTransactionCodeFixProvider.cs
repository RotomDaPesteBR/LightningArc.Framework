using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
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

        SemanticModel? semanticModel = await context
            .Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (
            semanticModel?.GetSymbolInfo(invocation, context.CancellationToken).Symbol
                is not IMethodSymbol method
            || DatabaseOperationRecognizer.FindTransactionParameter(method)
                is not IParameterSymbol parameter
        )
        {
            return;
        }

        InvocationExpressionSyntax newInvocation = AddTransactionArgument(invocation, parameter);
        Document newDocument = context.Document.WithSyntaxRoot(
            root.ReplaceNode(invocation, newInvocation)
        );
        if (
            !await IsSafeAsync(newDocument, invocation.SpanStart, method, context.CancellationToken)
                .ConfigureAwait(false)
        )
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

    /// <summary>
    /// Determines whether the changed call still compiles, still binds to
    /// <paramref name="method"/>, and passes the <c>RepositoryBase</c> transaction.
    /// </summary>
    private static async Task<bool> IsSafeAsync(
        Document newDocument,
        int invocationStart,
        IMethodSymbol method,
        CancellationToken cancellationToken
    )
    {
        SyntaxNode? root = await newDocument
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);
        SemanticModel? semanticModel = await newDocument
            .GetSemanticModelAsync(cancellationToken)
            .ConfigureAwait(false);

        InvocationExpressionSyntax? invocation = root
            ?.FindToken(invocationStart)
            .Parent?.AncestorsAndSelf()
            .OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(i =>
                i.SpanStart == invocationStart
                && i.ArgumentList.Arguments.LastOrDefault()?.Expression
                    is IdentifierNameSyntax { Identifier.ValueText: "Transaction" }
            );

        if (invocation == null || semanticModel == null)
        {
            return false;
        }

        // A local or member named "Transaction" may shadow the inherited field.
        ExpressionSyntax argument = invocation.ArgumentList.Arguments.Last().Expression;
        if (
            semanticModel.GetSymbolInfo(argument, cancellationToken).Symbol
                is not IFieldSymbol field
            || field.ContainingType.ToDisplayString()
                != "LightningArc.Data.ADO.Repositories.RepositoryBase"
        )
        {
            return false;
        }

        // Compare by ID: symbols from the two compilations are never equal.
        return semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol
                is IMethodSymbol newMethod
            && GetId(newMethod) == GetId(method)
            && semanticModel
                .GetDiagnostics(invocation.Span, cancellationToken)
                .All(d => d.Severity != DiagnosticSeverity.Error);
    }

    private static string? GetId(IMethodSymbol method) =>
        (method.ReducedFrom ?? method).OriginalDefinition.GetDocumentationCommentId();
}
