using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

/// <summary>
/// Code fix for LARC001 - Guards .Value access with an early return of the error, or wraps it
/// in a TryGetValue check.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ResultValueUnsafeAccessCodeFixProvider))]
[Shared]
public class ResultValueUnsafeAccessCodeFixProvider : CodeFixProvider
{
    /// <summary>Equivalence key of the early return action.</summary>
    public const string EarlyReturnKey = "LARC001.EarlyReturn";

    /// <summary>Equivalence key of the TryGetValue wrap action.</summary>
    public const string TryGetValueKey = "LARC001.TryGetValue";

    private const string _earlyReturnTitle = "Return the error early";
    private const string _title = "Use TryGetValue instead";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [ResultValueUnsafeAccessAnalyzer.DiagnosticId];

    public sealed override FixAllProvider GetFixAllProvider() =>
        SequentialFixAll.Create("Value", CreateFixedDocument);

    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        SemanticModel? model = await context
            .Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (root == null || model == null)
        {
            return;
        }

        MemberAccessExpressionSyntax? memberAccess = FixerSyntax.FindMemberAccess(
            root,
            context.Diagnostics[0].Location.SourceSpan,
            "Value"
        );

        if (memberAccess == null)
        {
            return;
        }

        foreach (
            (string key, string title) in new[]
            {
                (EarlyReturnKey, _earlyReturnTitle),
                (TryGetValueKey, _title),
            }
        )
        {
            Document? fixedDocument = CreateFixedDocument(
                context.Document,
                root,
                model,
                memberAccess,
                key,
                context.CancellationToken
            );

            if (fixedDocument != null)
            {
                context.RegisterCodeFix(
                    CodeAction.Create(
                        title: title,
                        createChangedDocument: _ => Task.FromResult(fixedDocument),
                        equivalenceKey: key
                    ),
                    diagnostics: context.Diagnostics
                );
            }
        }
    }

    /// <summary>
    /// Applies the action identified by <paramref name="equivalenceKey"/>, or returns null when
    /// it must not be offered for this access.
    /// </summary>
    private static Document? CreateFixedDocument(
        Document document,
        SyntaxNode root,
        SemanticModel model,
        MemberAccessExpressionSyntax memberAccess,
        string? equivalenceKey,
        CancellationToken cancellationToken
    )
    {
        StatementSyntax? statement = memberAccess
            .AncestorsAndSelf()
            .OfType<StatementSyntax>()
            .FirstOrDefault();

        if (statement == null)
        {
            return null;
        }

        if (equivalenceKey == EarlyReturnKey)
        {
            StatementSyntax? anchor = FindEarlyReturnAnchor(
                memberAccess,
                statement,
                model,
                cancellationToken
            );
            return anchor == null ? null : InsertEarlyReturn(document, root, anchor, memberAccess);
        }

        if (equivalenceKey != TryGetValueKey || !WrapSafety.CanWrap(statement, memberAccess, model))
        {
            return null;
        }

        string name = FixerSyntax.UniqueLocalName(model, statement.SpanStart, "value");
        return Wrap(document, root, memberAccess, statement, name);
    }

    /// <summary>
    /// Returns the statement the early return goes before, or null when the action must not be
    /// offered. The anchor is the first statement of the block that itself always reads the
    /// same receiver unguarded, so the guard never returns where the original did not throw.
    /// </summary>
    private static StatementSyntax? FindEarlyReturnAnchor(
        MemberAccessExpressionSyntax memberAccess,
        StatementSyntax statement,
        SemanticModel model,
        CancellationToken cancellationToken
    )
    {
        if (
            memberAccess.Expression is not IdentifierNameSyntax receiver
            || model.GetSymbolInfo(receiver, cancellationToken).Symbol
                is not { Kind: SymbolKind.Local or SymbolKind.Parameter } symbol
            || statement.Parent is not BlockSyntax block
            // In Fix All, an earlier guard may already cover this access.
            || !IsUnguardedValueAccess(memberAccess, symbol, model, cancellationToken)
            // A guard must not return on paths that never read the access.
            || !WrapSafety.IsDirectlyEvaluated(memberAccess, statement)
            || !ResultReturnContext.CanReturnError(
                memberAccess,
                model,
                ResultTypeRecognizer.Resolve(model.Compilation)
            )
        )
        {
            return null;
        }

        StatementSyntax anchor = block.Statements.First(s =>
            s == statement
            || s.DescendantNodes()
                .OfType<MemberAccessExpressionSyntax>()
                .Any(a =>
                    WrapSafety.IsDirectlyEvaluated(a, s)
                    && IsUnguardedValueAccess(a, symbol, model, cancellationToken)
                )
        );

        // The receiver must already hold, at the anchor, the value the access reads. This also
        // rejects a receiver declared by the anchor statement itself.
        DataFlowAnalysis? flow = model.AnalyzeDataFlow(anchor, statement);
        return
            flow is { Succeeded: true }
            && !flow.WrittenInside.Contains(symbol, SymbolEqualityComparer.Default)
            ? anchor
            : null;
    }

    private static bool IsUnguardedValueAccess(
        MemberAccessExpressionSyntax access,
        ISymbol receiver,
        SemanticModel model,
        CancellationToken cancellationToken
    ) =>
        access.Name.Identifier.ValueText == "Value"
        && access.Expression is IdentifierNameSyntax identifier
        && SymbolEqualityComparer.Default.Equals(
            model.GetSymbolInfo(identifier, cancellationToken).Symbol,
            receiver
        )
        && access.Parent?.IsKind(SyntaxKind.SuppressNullableWarningExpression) != true
        && !ResultAccessSafetyRecognizer.IsGuardedByIsSuccess(access, model)
        && !ResultAccessSafetyRecognizer.IsGuardedByTryCall(access, model, "TryGetValue")
        && !ResultAccessSafetyRecognizer.IsGuardedByPrecedingExit(access, model, "IsFailure");

    private static Document InsertEarlyReturn(
        Document document,
        SyntaxNode root,
        StatementSyntax anchor,
        MemberAccessExpressionSyntax memberAccess
    )
    {
        ExpressionSyntax receiver = memberAccess.Expression.WithoutTrivia();

        IfStatementSyntax guard = IfStatement(
                MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    receiver,
                    IdentifierName("IsFailure")
                ),
                ReturnStatement(
                    MemberAccessExpression(
                        SyntaxKind.SimpleMemberAccessExpression,
                        receiver,
                        IdentifierName("Error")
                    )
                )
            )
            .WithTrailingTrivia(FixerSyntax.DocumentEndOfLine(root))
            .WithAdditionalAnnotations(Formatter.Annotation);

        // Directives stay above the guard, which would otherwise land inside a conditional
        // region closed just before the anchor. Comments stay with the anchor.
        SyntaxTriviaList leading = anchor.GetLeadingTrivia();
        int split = leading.ToList().FindLastIndex(trivia => trivia.IsDirective) + 1;

        return document.WithSyntaxRoot(
            root.ReplaceNode(
                anchor,
                new SyntaxNode[]
                {
                    guard.WithLeadingTrivia(leading.Take(split)),
                    anchor.WithLeadingTrivia(leading.Skip(split)),
                }
            )
        );
    }

    private static Document Wrap(
        Document document,
        SyntaxNode root,
        MemberAccessExpressionSyntax memberAccess,
        StatementSyntax statement,
        string name
    )
    {
        ExpressionSyntax resultExpression = memberAccess.Expression;

        // Build: result.TryGetValue(out var value)
        InvocationExpressionSyntax tryGetValueInvocation = InvocationExpression(
                MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    resultExpression.WithoutLeadingTrivia().WithoutTrailingTrivia(),
                    IdentifierName("TryGetValue")
                )
            )
            .WithArgumentList(
                ArgumentList(
                    SeparatedList([
                        Argument(
                                DeclarationExpression(
                                    IdentifierName("var"),
                                    SingleVariableDesignation(Identifier(name))
                                )
                            )
                            .WithRefOrOutKeyword(Token(SyntaxKind.OutKeyword)),
                    ])
                )
            );

        // Build the replacement block statement
        ValueAccessRewriter rewriter = new(memberAccess, name);
        StatementSyntax rewritten = (StatementSyntax)rewriter.Visit(statement);

        IfStatementSyntax ifStatement = IfStatement(
                tryGetValueInvocation,
                Block(rewritten.WithoutLeadingTrivia())
            )
            .WithLeadingTrivia(statement.GetLeadingTrivia())
            .WithAdditionalAnnotations(Formatter.Annotation);

        SyntaxNode newRoot = root.ReplaceNode(statement, ifStatement);
        return document.WithSyntaxRoot(newRoot);
    }

    private class ValueAccessRewriter(MemberAccessExpressionSyntax valueAccess, string name)
        : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitMemberAccessExpression(
            MemberAccessExpressionSyntax node
        ) =>
            node.Name.Identifier.ValueText == "Value"
            && node.Expression.IsEquivalentTo(valueAccess.Expression)
                ? IdentifierName(name)
                    .WithLeadingTrivia(node.GetLeadingTrivia())
                    .WithTrailingTrivia(node.GetTrailingTrivia())
                : base.VisitMemberAccessExpression(node);
    }
}
