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
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC060 - appends <c>.ToEndpointResult()</c> to the lambda's
/// returned expression. Expression-bodied lambdas need a single edit; block-bodied
/// lambdas get one edit per <c>return</c> (all applied by the same action). The extension's
/// namespace is imported when needed, and the fix is withheld when it would not compile.
/// </summary>
[ExportCodeFixProvider(
    LanguageNames.CSharp,
    Name = nameof(MinimalApiResultMappingCodeFixProvider)
)]
[Shared]
public class MinimalApiResultMappingCodeFixProvider : CodeFixProvider
{
    private const string _title = "Append .ToEndpointResult()";
    private const string _methodName = "ToEndpointResult";
    private const string _extensionsNamespace = "LightningArc.Results.AspNetCore";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [MinimalApiResultMappingAnalyzer.DiagnosticId];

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

        // Diagnostic location is the whole lambda's span.
        TextSpan diagnosticSpan = context.Diagnostics[0].Location.SourceSpan;
        SyntaxNode? node = root.FindNode(diagnosticSpan, getInnermostNodeForTie: true);

        LambdaExpressionSyntax? lambda =
            node as LambdaExpressionSyntax
            ?? node?.AncestorsAndSelf().OfType<LambdaExpressionSyntax>().FirstOrDefault();

        SemanticModel? model = await context
            .Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (lambda == null || model == null)
        {
            return;
        }

        List<ExpressionSyntax> targets = RewriteTargets(lambda);

        if (
            targets.Count == 0
            || !CanRewrite(model, lambda, targets, context.CancellationToken)
        )
        {
            return;
        }

        bool needsUsing = targets.Any(target => !IsMappingInScope(model, target));

        if (needsUsing && !CanImportMapping(model.Compilation, root))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _title,
                createChangedDocument: c =>
                    AppendToExpressionsAsync(context.Document, targets, needsUsing, c),
                equivalenceKey: nameof(MinimalApiResultMappingCodeFixProvider)
            ),
            context.Diagnostics[0]
        );
    }

    /// <summary>
    /// The expressions whose values <paramref name="lambda"/> returns.
    /// </summary>
    private static List<ExpressionSyntax> RewriteTargets(LambdaExpressionSyntax lambda)
    {
        if (lambda.ExpressionBody != null)
        {
            return [lambda.ExpressionBody];
        }

        if (lambda.Block == null)
        {
            return [];
        }

        // Only returns that belong to this lambda count — returns inside a
        // nested lambda, anonymous method, or local function declared in the
        // handler would map a different Result. The owner is the nearest
        // enclosing function: when it is not this exact lambda instance, the
        // return belongs to a nested function and is left untouched.
        // Ancestor comparison is by instance: these nodes all come from the
        // same root the lambda was located in, so the parent chain reaches
        // that exact lambda instance.
        return lambda
            .Block.DescendantNodes()
            .OfType<ReturnStatementSyntax>()
            .Where(r =>
                r.Expression != null && OwningFunction(r) == (SyntaxNode)lambda
            )
            .Select(r => r.Expression!)
            .ToList();
    }

    /// <summary>
    /// Whether mapping every target still compiles: the lambda's return type must not be
    /// fixed to a Result, and all targets must be of one and the same Result type (mixed
    /// types would map to endpoint results without a common return type).
    /// </summary>
    private static bool CanRewrite(
        SemanticModel model,
        LambdaExpressionSyntax lambda,
        List<ExpressionSyntax> targets,
        CancellationToken cancellationToken
    )
    {
        if (lambda is ParenthesizedLambdaExpressionSyntax { ReturnType: not null })
        {
            return false;
        }

        ResultTypeRecognizer recognizer = ResultTypeRecognizer.Resolve(model.Compilation);

        if (
            model.GetTypeInfo(lambda, cancellationToken).ConvertedType
                is INamedTypeSymbol { DelegateInvokeMethod.ReturnType: var returnType }
            && (
                recognizer.IsResultType(returnType)
                || returnType is INamedTypeSymbol { TypeArguments.Length: 1 } wrapper
                    && recognizer.IsResultType(wrapper.TypeArguments[0])
            )
        )
        {
            return false;
        }

        ITypeSymbol? first = model.GetTypeInfo(targets[0], cancellationToken).Type;

        return recognizer.IsResultType(first)
            && !targets.Any(IsTargetTyped)
            && targets.All(target =>
                SymbolEqualityComparer.Default.Equals(
                    model.GetTypeInfo(target, cancellationToken).Type,
                    first
                )
            );
    }

    // `default` and `new()` report the type they convert to, but have none of their own to
    // call a member on.
    private static bool IsTargetTyped(ExpressionSyntax expression) =>
        expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => IsTargetTyped(
                parenthesized.Expression
            ),
            ImplicitObjectCreationExpressionSyntax => true,
            _ => expression.IsKind(SyntaxKind.DefaultLiteralExpression),
        };

    private static bool IsMappingInScope(SemanticModel model, ExpressionSyntax target) =>
        !model
            .LookupSymbols(
                target.SpanStart,
                container: model.GetTypeInfo(target).Type,
                name: _methodName,
                includeReducedExtensionMethods: true
            )
            .IsEmpty;

    // An import that already exists yet leaves the method out of scope (it sits in another
    // namespace block) cannot be repaired by adding one.
    private static bool CanImportMapping(Compilation compilation, SyntaxNode root) =>
        compilation.GetTypeByMetadataName(_extensionsNamespace + ".ResultExtensions") != null
        && root is CompilationUnitSyntax unit
        && UsingDirectives.AddIfMissing(unit, _extensionsNamespace, LineFeed) != unit;

    private static SyntaxNode? OwningFunction(ReturnStatementSyntax r) =>
        r.Ancestors().FirstOrDefault(a =>
            a
                is LambdaExpressionSyntax
                    or AnonymousMethodExpressionSyntax
                    or LocalFunctionStatementSyntax
                    or MethodDeclarationSyntax
        );

    private static InvocationExpressionSyntax ToEndpointResult(ExpressionSyntax expression) =>
        InvocationExpression(
            MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                FixerSyntax.ParenthesizeIfNeeded(expression.WithoutTrivia()),
                IdentifierName(_methodName)
            )
        );

    private static async Task<Document> AppendToExpressionsAsync(
        Document document,
        List<ExpressionSyntax> targets,
        bool addUsing,
        CancellationToken cancellationToken
    )
    {
        // DocumentEditor applies all replacements atomically against the
        // original tree, so several `return`s never go stale on each other
        // the way sequential ReplaceNode calls would.
        DocumentEditor? editor = await DocumentEditor
            .CreateAsync(document, cancellationToken)
            .ConfigureAwait(false);

        foreach (ExpressionSyntax target in targets)
        {
            editor.ReplaceNode(
                target,
                ToEndpointResult(target)
                    .WithTriviaFrom(target)
                    .WithAdditionalAnnotations(Formatter.Annotation)
            );
        }

        Document changed = editor.GetChangedDocument();

        if (
            !addUsing
            || await changed.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false)
                is not CompilationUnitSyntax root
        )
        {
            return changed;
        }

        return changed.WithSyntaxRoot(
            UsingDirectives.AddIfMissing(
                root,
                _extensionsNamespace,
                FixerSyntax.DocumentEndOfLine(root)
            )
        );
    }
}
