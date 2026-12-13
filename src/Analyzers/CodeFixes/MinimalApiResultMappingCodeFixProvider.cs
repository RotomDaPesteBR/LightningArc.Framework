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
/// Code fix for LARC060 - appends <c>.ToEndpointResult()</c> to the lambda's
/// returned expression. Expression-bodied lambdas need a single edit; block-bodied
/// lambdas get one edit per <c>return</c> (all applied by the same action). The extension's
/// namespace is imported when needed. Task-returning targets are awaited, which makes the
/// lambda <c>async</c>. The fix is withheld when it would not compile or would change behavior.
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

        // A method-group diagnostic may sit inside an unrelated lambda, so the span must match.
        LambdaExpressionSyntax? lambda = node
            ?.DescendantNodesAndSelf()
            .OfType<LambdaExpressionSyntax>()
            .FirstOrDefault(l => l.Span == diagnosticSpan)
            ?? node?.AncestorsAndSelf()
                .OfType<LambdaExpressionSyntax>()
                .FirstOrDefault(l => l.Span == diagnosticSpan);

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

        if (
            !await StaysValidAsync(
                    context.Document,
                    lambda,
                    targets,
                    needsUsing,
                    context.CancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _title,
                createChangedDocument: c =>
                    RewriteAsync(context.Document, lambda, targets, needsUsing, c),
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
    /// fixed to a Result, and all targets must be of one and the same Result type, or task of
    /// it (mixed types would map to endpoint results without a common return type).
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
            && recognizer.IsResultType(ResultTypeRecognizer.UnwrapTask(returnType))
        )
        {
            return false;
        }

        ITypeSymbol? first = model.GetTypeInfo(targets[0], cancellationToken).Type;

        bool isAsync = !lambda.AsyncKeyword.IsKind(SyntaxKind.None);
        ITypeSymbol? value = isAsync ? first : ResultTypeRecognizer.UnwrapTask(first);

        // Awaiting inside these would extend the resource's lifetime or start catching the
        // task's exceptions, unlike returning the task.
        if (
            !isAsync
            && !SymbolEqualityComparer.Default.Equals(value, first)
            && HasScopeAroundReturns(lambda)
        )
        {
            return false;
        }

        return recognizer.IsResultType(value)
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
                container: ResultTypeRecognizer.UnwrapTask(model.GetTypeInfo(target).Type),
                name: _methodName,
                includeReducedExtensionMethods: true
            )
            .IsEmpty;

    // An import that already exists yet leaves the method out of scope (it sits in another
    // namespace block) cannot be repaired by adding one.
    private static bool CanImportMapping(Compilation compilation, SyntaxNode root) =>
        compilation.GetTypeByMetadataName(_extensionsNamespace + ".ResultExtensions") != null
        && root is CompilationUnitSyntax unit
        && !UsingDirectives.Exists(unit, _extensionsNamespace);

    private static SyntaxNode? OwningFunction(ReturnStatementSyntax r) =>
        r.Ancestors().FirstOrDefault(a =>
            a
                is LambdaExpressionSyntax
                    or AnonymousMethodExpressionSyntax
                    or LocalFunctionStatementSyntax
                    or MethodDeclarationSyntax
        );

    private static bool HasScopeAroundReturns(LambdaExpressionSyntax lambda) =>
        lambda
            .Body.DescendantNodesAndSelf(n => n is not AnonymousFunctionExpressionSyntax)
            .Any(n =>
                n is TryStatementSyntax or UsingStatementSyntax or CommonForEachStatementSyntax
                || n is LocalDeclarationStatementSyntax local
                    && !local.UsingKeyword.IsKind(SyntaxKind.None)
            );

    private static ExpressionSyntax ToEndpointResult(ExpressionSyntax expression, bool await)
    {
        ExpressionSyntax value = expression.WithoutTrivia();

        if (await)
        {
            // The trailing space keeps the unformatted text valid for the compile check.
            value = AwaitExpression(
                Token(SyntaxKind.AwaitKeyword).WithTrailingTrivia(Space),
                FixerSyntax.ParenthesizeIfNeeded(value)
            );
        }

        return InvocationExpression(
            MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                FixerSyntax.ParenthesizeIfNeeded(value),
                IdentifierName(_methodName)
            )
        );
    }

    private static LambdaExpressionSyntax Rewrite(
        SemanticModel model,
        LambdaExpressionSyntax lambda,
        List<ExpressionSyntax> targets,
        CancellationToken cancellationToken
    )
    {
        HashSet<ExpressionSyntax> tasks =
        [
            .. targets.Where(target =>
                model.GetTypeInfo(target, cancellationToken).Type is { } type
                && !SymbolEqualityComparer.Default.Equals(
                    ResultTypeRecognizer.UnwrapTask(type),
                    type
                )
            ),
        ];

        LambdaExpressionSyntax rewritten = lambda.ReplaceNodes(
            targets,
            (target, _) =>
                ToEndpointResult(target, tasks.Contains(target))
                    .WithTriviaFrom(target)
                    .WithAdditionalAnnotations(Formatter.Annotation)
        );

        if (tasks.Count > 0 && rewritten.AsyncKeyword.IsKind(SyntaxKind.None))
        {
            SyntaxTriviaList leading = rewritten.GetLeadingTrivia();
            rewritten = rewritten
                .WithoutLeadingTrivia()
                .WithAsyncKeyword(Token(SyntaxKind.AsyncKeyword).WithTrailingTrivia(Space));
            rewritten = rewritten.WithLeadingTrivia(leading);
        }

        return rewritten;
    }

    private static async Task<Document> RewriteAsync(
        Document document,
        LambdaExpressionSyntax lambda,
        List<ExpressionSyntax> targets,
        bool addUsing,
        CancellationToken cancellationToken
    )
    {
        SemanticModel model = (
            await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false)
        )!;
        SyntaxNode root = (
            await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false)
        )!;

        root = root.ReplaceNode(lambda, Rewrite(model, lambda, targets, cancellationToken));

        if (addUsing && root is CompilationUnitSyntax unit)
        {
            root = UsingDirectives.AddIfMissing(
                unit,
                _extensionsNamespace,
                FixerSyntax.DocumentEndOfLine(unit)
            );
        }

        return document.WithSyntaxRoot(root);
    }

    /// <summary>
    /// Compiles the rewritten document: no new errors may appear, and the Map call must still
    /// bind to the same overload (a <c>RequestDelegate</c> one would discard the value).
    /// </summary>
    private static async Task<bool> StaysValidAsync(
        Document document,
        LambdaExpressionSyntax lambda,
        List<ExpressionSyntax> targets,
        bool addUsing,
        CancellationToken cancellationToken
    )
    {
        SemanticModel model = (
            await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false)
        )!;
        InvocationExpressionSyntax? invocation = lambda
            .Ancestors()
            .OfType<InvocationExpressionSyntax>()
            .FirstOrDefault();
        SyntaxAnnotation marker = new();

        // The annotation follows the invocation into the changed document.
        Document marked = document;
        if (invocation != null)
        {
            SyntaxNode root = (
                await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false)
            )!;
            marked = document.WithSyntaxRoot(
                root.ReplaceNode(invocation, invocation.WithAdditionalAnnotations(marker))
            );
        }

        SyntaxNode markedRoot = (
            await marked.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false)
        )!;
        LambdaExpressionSyntax markedLambda = markedRoot
            .DescendantNodes()
            .OfType<LambdaExpressionSyntax>()
            .First(l => l.Span == lambda.Span);

        Document changed = await RewriteAsync(
                marked,
                markedLambda,
                RewriteTargets(markedLambda),
                addUsing,
                cancellationToken
            )
            .ConfigureAwait(false);
        SemanticModel changedModel = (
            await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false)
        )!;

        if (ErrorCount(changedModel, cancellationToken) > ErrorCount(model, cancellationToken))
        {
            return false;
        }

        if (invocation == null)
        {
            return true;
        }

        SyntaxNode changedInvocation = (
            await changed.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false)
        )!
            .GetAnnotatedNodes(marker)
            .Single();

        return model.GetSymbolInfo(invocation, cancellationToken).Symbol?.ToDisplayString()
            == changedModel
                .GetSymbolInfo(changedInvocation, cancellationToken)
                .Symbol?.ToDisplayString();
    }

    private static int ErrorCount(SemanticModel model, CancellationToken cancellationToken) =>
        model
            .GetDiagnostics(cancellationToken: cancellationToken)
            .Count(d => d.Severity == DiagnosticSeverity.Error);
}
