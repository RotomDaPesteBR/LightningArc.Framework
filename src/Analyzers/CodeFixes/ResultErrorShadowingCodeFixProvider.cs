using System.Collections.Generic;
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
/// Code fix for LARC005 - rewrites <c>return &lt;newError&gt;;</c> to
/// <c>return &lt;guard&gt;.Error + &lt;newError&gt;;</c> so the original failure is
/// preserved instead of shadowed. For <c>return Result.Failure(&lt;newError&gt;);</c> the
/// argument is rewritten instead. The guard is resolved with the same
/// <see cref="FailureGuardResolver"/> logic the analyzer uses — never re-derived.
/// </summary>
[ExportCodeFixProvider(
    LanguageNames.CSharp,
    Name = nameof(ResultErrorShadowingCodeFixProvider)
)]
[Shared]
public class ResultErrorShadowingCodeFixProvider : CodeFixProvider
{
    private const string _title = "Preserve the original error";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [ResultErrorShadowingAnalyzer.DiagnosticId];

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

        // Diagnostic location is the returned new-error expression. Anchor on the
        // enclosing return/arrow instead of the raw span so tie-breaks resolve
        // to the statement being rewritten.
        TextSpan diagnosticSpan = context.Diagnostics[0].Location.SourceSpan;
        SyntaxNode? node = root.FindNode(diagnosticSpan, getInnermostNodeForTie: true);

        SyntaxNode? holder = node
            ?.AncestorsAndSelf()
            .FirstOrDefault(n =>
                n is ReturnStatementSyntax or ArrowExpressionClauseSyntax
            );

        ExpressionSyntax? returned = holder switch
        {
            ReturnStatementSyntax ret => ret.Expression,
            ArrowExpressionClauseSyntax arrow => arrow.Expression,
            _ => null,
        };

        if (holder == null || returned == null)
        {
            return;
        }

        SemanticModel? semanticModel = await context
            .Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (semanticModel == null)
        {
            return;
        }

        ResultTypeRecognizer recognizer = ResultTypeRecognizer.Resolve(
            semanticModel.Compilation
        );

        if (!recognizer.IsAvailable)
        {
            return;
        }

        ImmutableArray<FailureGuard> guards = FailureGuardResolver.FindActiveFailureGuards(
            returned,
            semanticModel
        );

        // The fix reads `.Error` again: a receiver such as `Load()` would be evaluated a
        // second time, and one written since the check may no longer be a failure.
        if (
            guards.Length == 0
            || !guards.All(guard =>
                CanRepeat(guard.Receiver, semanticModel)
                && !IsWrittenBefore(guard, returned, semanticModel)
            )
        )
        {
            return;
        }

        // There is no `Error + Result` overload, so for `Result.Failure(error)` the
        // argument is combined instead of the whole return.
        ExpressionSyntax? failureArgument = GetFailureArgument(
            returned,
            semanticModel,
            recognizer
        );
        ExpressionSyntax target = failureArgument ?? returned;

        ITypeSymbol? targetType = semanticModel.GetTypeInfo(target).Type;
        if (targetType == null || !recognizer.IsErrorType(targetType))
        {
            return;
        }

        // `+` yields `Error`, which must still convert to the type the return expects
        // (it does not for a method returning a type derived from `Error`).
        if (
            failureArgument == null
            && semanticModel.GetTypeInfo(returned).ConvertedType is { } expectedType
            && !semanticModel
                .Compilation.ClassifyCommonConversion(recognizer.ErrorType!, expectedType)
                .IsImplicit
        )
        {
            return;
        }

        ExpressionSyntax combined = Combine(target, guards, recognizer);

        // Withhold when the combination does not bind, e.g. a target-typed operand.
        if (
            semanticModel
                .GetSpeculativeSymbolInfo(
                    target.SpanStart,
                    combined,
                    SpeculativeBindingOption.BindAsExpression
                )
                .Symbol
            is not IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator }
        )
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: _title,
                createChangedDocument: c =>
                    ReplaceAsync(context.Document, target, combined, c),
                equivalenceKey: nameof(ResultErrorShadowingCodeFixProvider)
            ),
            context.Diagnostics[0]
        );
    }

    /// <summary>
    /// The argument of <paramref name="returned"/> when it is a call to
    /// <c>Result.Failure(Error)</c> or <c>Result&lt;TValue&gt;.Failure(Error)</c>;
    /// otherwise null.
    /// </summary>
    private static ExpressionSyntax? GetFailureArgument(
        ExpressionSyntax returned,
        SemanticModel semanticModel,
        ResultTypeRecognizer recognizer
    ) =>
        returned is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } invocation
        && semanticModel.GetSymbolInfo(invocation).Symbol
            is IMethodSymbol { Name: "Failure", IsStatic: true, Parameters.Length: 1 } method
        && IsLibraryResult(method.ContainingType, semanticModel.Compilation, recognizer)
        && recognizer.IsErrorType(method.Parameters[0].Type)
            ? invocation.ArgumentList.Arguments[0].Expression
            : null;

    /// <summary>
    /// Whether <paramref name="type"/> is <c>Result</c> or <c>Result&lt;TValue&gt;</c>
    /// itself, not a type derived from them.
    /// </summary>
    private static bool IsLibraryResult(
        INamedTypeSymbol type,
        Compilation compilation,
        ResultTypeRecognizer recognizer
    ) =>
        SymbolEqualityComparer.Default.Equals(type, recognizer.ResultType)
        || SymbolEqualityComparer.Default.Equals(
            type.OriginalDefinition,
            compilation.GetTypeByMetadataName("LightningArc.Results.Result`1")
        );

    /// <summary>
    /// Whether reading <paramref name="receiver"/> again is safe: a chain of locals,
    /// parameters, fields and properties, with no calls or element accesses.
    /// </summary>
    private static bool CanRepeat(ExpressionSyntax receiver, SemanticModel semanticModel) =>
        receiver switch
        {
            ThisExpressionSyntax or BaseExpressionSyntax => true,
            MemberAccessExpressionSyntax access
                when access.IsKind(SyntaxKind.SimpleMemberAccessExpression) =>
                CanRepeat(access.Expression, semanticModel),
            SimpleNameSyntax => semanticModel.GetSymbolInfo(receiver).Symbol
                is ILocalSymbol
                    or IParameterSymbol
                    or IFieldSymbol
                    or IPropertySymbol
                    or INamespaceOrTypeSymbol,
            AliasQualifiedNameSyntax or PredefinedTypeSyntax => true,
            _ => false,
        };

    /// <summary>
    /// Whether any part of the guard's receiver is written inside the guard before
    /// <paramref name="returned"/> can run: earlier in the text, or anywhere in a loop
    /// of the guard that also contains it.
    /// </summary>
    private static bool IsWrittenBefore(
        FailureGuard guard,
        ExpressionSyntax returned,
        SemanticModel semanticModel
    )
    {
        ImmutableArray<ISymbol> chain =
        [
            .. guard
                .Receiver.DescendantNodesAndSelf()
                .OfType<SimpleNameSyntax>()
                .Select(name => semanticModel.GetSymbolInfo(name).Symbol)
                .OfType<ISymbol>(),
        ];

        ImmutableArray<SyntaxNode> loops =
        [
            .. returned
                .Ancestors()
                .TakeWhile(node => node != guard.Body.Parent)
                .Where(node =>
                    node
                        is ForStatementSyntax
                            or CommonForEachStatementSyntax
                            or WhileStatementSyntax
                            or DoStatementSyntax
                ),
        ];

        return guard
            .Body.DescendantNodes()
            .Where(node =>
                node.SpanStart < returned.SpanStart
                || loops.Any(loop => loop.Span.Contains(node.Span))
            )
            .SelectMany(WrittenExpressions)
            .Any(written =>
                semanticModel.GetSymbolInfo(written).Symbol is { } symbol
                && chain.Contains(symbol, SymbolEqualityComparer.Default)
            );
    }

    /// <summary>
    /// The expressions <paramref name="node"/> writes to, or exposes for writing.
    /// </summary>
    private static IEnumerable<ExpressionSyntax> WrittenExpressions(SyntaxNode node) =>
        node switch
        {
            AssignmentExpressionSyntax assignment => Targets(assignment.Left),
            PrefixUnaryExpressionSyntax prefix
                when prefix.IsKind(SyntaxKind.PreIncrementExpression)
                    || prefix.IsKind(SyntaxKind.PreDecrementExpression) => [prefix.Operand],
            PostfixUnaryExpressionSyntax postfix
                when postfix.IsKind(SyntaxKind.PostIncrementExpression)
                    || postfix.IsKind(SyntaxKind.PostDecrementExpression) => [postfix.Operand],
            ArgumentSyntax argument
                when argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword)
                    || argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) =>
            [
                argument.Expression,
            ],
            RefExpressionSyntax reference => [reference.Expression],
            _ => [],
        };

    /// <summary>
    /// The assignment target, or each element of a deconstruction target.
    /// </summary>
    private static IEnumerable<ExpressionSyntax> Targets(ExpressionSyntax left) =>
        left is TupleExpressionSyntax tuple
            ? tuple.Arguments.SelectMany(argument => Targets(argument.Expression))
            : [left];

    /// <summary>
    /// Builds <c>g1.Error + g2.Error + &lt;newError&gt;</c>, chaining every guard
    /// left-associatively and parenthesizing the new error when needed.
    /// </summary>
    private static ExpressionSyntax Combine(
        ExpressionSyntax newError,
        ImmutableArray<FailureGuard> guards,
        ResultTypeRecognizer recognizer
    )
    {
        ExpressionSyntax combined = GuardAccess(guards[0], recognizer);
        for (int i = 1; i < guards.Length; i++)
        {
            combined = BinaryExpression(
                SyntaxKind.AddExpression,
                combined,
                GuardAccess(guards[i], recognizer)
            );
        }

        return BinaryExpression(
            SyntaxKind.AddExpression,
            combined,
            FixerSyntax.ParenthesizeIfNeeded(newError.WithoutTrivia())
        )
            .WithTriviaFrom(newError)
            .WithAdditionalAnnotations(Formatter.Annotation);
    }

    private static async Task<Document> ReplaceAsync(
        Document document,
        ExpressionSyntax target,
        ExpressionSyntax replacement,
        CancellationToken cancellationToken
    )
    {
        SyntaxNode? root = await document
            .GetSyntaxRootAsync(cancellationToken)
            .ConfigureAwait(false);

        return root == null
            ? document
            : document.WithSyntaxRoot(root.ReplaceNode(target, replacement));
    }

    /// <summary>
    /// The expression that references a guard's error: the guard condition's own
    /// receiver followed by <c>.Error</c>, or the bare receiver for guards that
    /// already are an <c>Error</c> (where <c>.Error</c> would not compile).
    /// </summary>
    private static ExpressionSyntax GuardAccess(
        FailureGuard guard,
        ResultTypeRecognizer recognizer
    )
    {
        ExpressionSyntax receiver = guard.Receiver.WithoutTrivia();

        if (recognizer.IsErrorType(guard.Symbol.GetSymbolType()))
        {
            return receiver;
        }

        return MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            receiver,
            IdentifierName("Error")
        );
    }
}
