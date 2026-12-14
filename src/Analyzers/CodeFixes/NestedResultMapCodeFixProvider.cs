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

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC009 - renames <c>Map</c>/<c>MapAsync</c> to <c>Bind</c>/<c>BindAsync</c>.
/// The fix is withheld when the rewrite would not compile or would keep the Result nested.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(NestedResultMapCodeFixProvider))]
[Shared]
public class NestedResultMapCodeFixProvider : CodeFixProvider
{
    /// <summary>Equivalence key of the rename action.</summary>
    public const string UseBindKey = "LARC009.UseBind";

    /// <inheritdoc />
    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [NestedResultMapAnalyzer.DiagnosticId];

    /// <inheritdoc />
    public sealed override FixAllProvider GetFixAllProvider() =>
        WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (
            root?.FindToken(context.Diagnostics[0].Location.SourceSpan.Start).Parent
                is not SimpleNameSyntax name
            || name.FirstAncestorOrSelf<InvocationExpressionSyntax>() is not { } invocation
        )
        {
            return;
        }

        string newName = name.Identifier.ValueText == "Map" ? "Bind" : "BindAsync";

        SyntaxAnnotation marker = new();
        Document changed = context.Document.WithSyntaxRoot(
            root.ReplaceNode(
                invocation,
                invocation
                    .ReplaceToken(
                        name.Identifier,
                        SyntaxFactory
                            .Identifier(newName)
                            .WithTriviaFrom(name.Identifier)
                    )
                    .WithAdditionalAnnotations(marker)
            )
        );

        if (
            !await IsValidAsync(
                    context.Document,
                    invocation,
                    changed,
                    marker,
                    newName,
                    context.CancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: "Use " + newName,
                createChangedDocument: _ => Task.FromResult(changed),
                equivalenceKey: UseBindKey
            ),
            context.Diagnostics[0]
        );
    }

    /// <summary>
    /// No new errors may appear, the call must bind to the pipeline <paramref name="newName"/>,
    /// and the Result must really lose a level of nesting.
    /// </summary>
    private static async Task<bool> IsValidAsync(
        Document original,
        InvocationExpressionSyntax invocation,
        Document changed,
        SyntaxAnnotation marker,
        string newName,
        CancellationToken cancellationToken
    )
    {
        if (
            !await RewriteValidation
                .AddsNoErrorsAsync(original, changed, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            return false;
        }

        SemanticModel model = (
            await original.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false)
        )!;
        SemanticModel changedModel = (
            await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false)
        )!;
        InvocationExpressionSyntax rewritten = (
            await changed.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false)
        )!
            .GetAnnotatedNodes(marker)
            .OfType<InvocationExpressionSyntax>()
            .Single();

        // Explicit type arguments can make Bind wrap the lambda's Result again, and so can a
        // target typed as the nested Result, through the implicit conversion from the value.
        return changedModel.GetSymbolInfo(rewritten, cancellationToken).Symbol
                is IMethodSymbol bound
            && ResultPipelineMethods.IsPipelineMethod(bound, newName)
            && bound.ReturnType.ToDisplayString()
                != (
                    model.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol
                )?.ReturnType.ToDisplayString()
            && (
                !changedModel
                    .GetConversion(Value(rewritten), cancellationToken)
                    .IsUserDefined
                || model.GetConversion(Value(invocation), cancellationToken).IsUserDefined
            );
    }

    /// <summary>
    /// The expression that carries the value of <paramref name="expression"/> to its target:
    /// the expression itself, or the <c>await</c> around it.
    /// </summary>
    private static ExpressionSyntax Value(ExpressionSyntax expression) =>
        expression.Parent switch
        {
            ParenthesizedExpressionSyntax parenthesized => Value(parenthesized),
            AwaitExpressionSyntax awaited => Value(awaited),
            MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "ConfigureAwait",
                Parent: InvocationExpressionSyntax configured
            } => Value(configured),
            _ => expression,
        };
}
