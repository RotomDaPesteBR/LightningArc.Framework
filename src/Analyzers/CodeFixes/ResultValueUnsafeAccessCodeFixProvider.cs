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

    private const string _earlyReturnTitle = "Return the error early";
    private const string _title = "Use TryGetValue instead";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [ResultValueUnsafeAccessAnalyzer.DiagnosticId];

    // Fix All covers the early return only.
    public sealed override FixAllProvider GetFixAllProvider() =>
        SequentialFixAll.Create(
            "Value",
            (document, root, model, memberAccess, key, cancellationToken) =>
                key == EarlyReturnKey
                    ? TryReturnEarly(document, root, model, memberAccess, cancellationToken)
                    : null
        );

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

        Document? earlyReturn = TryReturnEarly(
            context.Document,
            root,
            model,
            memberAccess,
            context.CancellationToken
        );
        if (earlyReturn != null)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    title: _earlyReturnTitle,
                    createChangedDocument: _ => Task.FromResult(earlyReturn),
                    equivalenceKey: EarlyReturnKey
                ),
                diagnostics: context.Diagnostics
            );
        }

        Document? wrapped = TryWrap(context.Document, root, model, memberAccess);
        if (wrapped != null)
        {
            // Without a key no Fix All is offered: skipping a statement on failure is a
            // decision to take at each site.
#pragma warning disable RS1010
            context.RegisterCodeFix(
                CodeAction.Create(
                    title: _title,
                    createChangedDocument: _ => Task.FromResult(wrapped),
                    equivalenceKey: null
                ),
                diagnostics: context.Diagnostics
            );
#pragma warning restore RS1010
        }
    }

    /// <summary>
    /// Guards the access with an early return, or returns null when that must not be offered.
    /// </summary>
    private static Document? TryReturnEarly(
        Document document,
        SyntaxNode root,
        SemanticModel model,
        MemberAccessExpressionSyntax memberAccess,
        CancellationToken cancellationToken
    )
    {
        StatementSyntax? statement = FindStatement(memberAccess);
        StatementSyntax? anchor =
            statement == null
                ? null
                : FindEarlyReturnAnchor(memberAccess, statement, model, cancellationToken);

        return anchor == null ? null : InsertEarlyReturn(document, root, anchor, memberAccess);
    }

    /// <summary>
    /// Wraps the statement in a TryGetValue check, or returns null when that must not be
    /// offered.
    /// </summary>
    private static Document? TryWrap(
        Document document,
        SyntaxNode root,
        SemanticModel model,
        MemberAccessExpressionSyntax memberAccess
    )
    {
        StatementSyntax? statement = FindStatement(memberAccess);
        if (statement == null || !WrapSafety.CanWrap(statement, memberAccess, model))
        {
            return null;
        }

        string name = FixerSyntax.UniqueLocalName(model, statement.SpanStart, "value");
        return Wrap(document, root, model, memberAccess, statement, name);
    }

    private static StatementSyntax? FindStatement(MemberAccessExpressionSyntax memberAccess) =>
        memberAccess.AncestorsAndSelf().OfType<StatementSyntax>().FirstOrDefault();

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
            && ResultReturnContext.CanInsertReturn(
                anchor,
                afterStatement: false,
                model,
                ResultTypeRecognizer.Resolve(model.Compilation)
            )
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
        SemanticModel model,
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
        StatementSyntax rewritten = FixerSyntax.ReplaceReceiverReads(
            statement,
            memberAccess,
            name,
            model
        );

        IfStatementSyntax ifStatement = IfStatement(
                tryGetValueInvocation,
                Block(rewritten.WithoutLeadingTrivia())
            )
            .WithLeadingTrivia(statement.GetLeadingTrivia())
            .WithAdditionalAnnotations(Formatter.Annotation);

        SyntaxNode newRoot = root.ReplaceNode(statement, ifStatement);
        return document.WithSyntaxRoot(newRoot);
    }
}
