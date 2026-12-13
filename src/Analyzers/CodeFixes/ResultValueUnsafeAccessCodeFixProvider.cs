using System.Collections.Immutable;
using System.Composition;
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
        WellKnownFixAllProviders.BatchFixer;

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

        // Try to find the member access at the diagnostic location
        TextSpan diagnosticSpan = context.Diagnostics[0].Location.SourceSpan;
        SyntaxNode? node = root.FindToken(diagnosticSpan.Start).Parent;

        // Walk up to find the MemberAccessExpressionSyntax containing ".Value"
        MemberAccessExpressionSyntax? memberAccess = node
            ?.AncestorsAndSelf()
            .OfType<MemberAccessExpressionSyntax>()
            .FirstOrDefault(ma =>
                ma.Name.Span.Start == diagnosticSpan.Start
                && ma.Name.Identifier.ValueText == "Value"
            );

        if (memberAccess == null)
        {
            return;
        }

        // Find the enclosing statement
        StatementSyntax? statement = memberAccess
            .AncestorsAndSelf()
            .OfType<StatementSyntax>()
            .FirstOrDefault();

        if (statement == null)
        {
            return;
        }

        StatementSyntax? anchor = FindEarlyReturnAnchor(
            memberAccess,
            statement,
            model,
            context.CancellationToken
        );
        if (anchor != null)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    title: _earlyReturnTitle,
                    createChangedDocument: _ =>
                        Task.FromResult(
                            InsertEarlyReturn(context.Document, root, anchor, memberAccess)
                        ),
                    equivalenceKey: EarlyReturnKey
                ),
                diagnostics: context.Diagnostics
            );
        }

        if (WrapSafety.CanWrap(statement, model))
        {
            string name = FixerSyntax.UniqueLocalName(model, statement.SpanStart, "value");
            context.RegisterCodeFix(
                CodeAction.Create(
                    title: _title,
                    createChangedDocument: _ =>
                        Task.FromResult(
                            Wrap(context.Document, root, memberAccess, statement, name)
                        ),
                    equivalenceKey: TryGetValueKey
                ),
                diagnostics: context.Diagnostics
            );
        }
    }

    /// <summary>
    /// Returns the statement the early return goes before, or null when the action must not be
    /// offered. The anchor is the first statement of the block with an unguarded access on the
    /// same receiver, so every diagnostic on that receiver produces the identical edit.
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
            // A lambda or local function between the access and the statement has its own
            // return type, and the guard would land outside of it.
            || statement is LocalFunctionStatementSyntax
            || memberAccess
                .Ancestors()
                .TakeWhile(a => a != statement)
                .Any(ResultReturnContext.IsFunctionBoundary)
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
                .Any(a => IsUnguardedValueAccess(a, symbol, model, cancellationToken))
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

        return document.WithSyntaxRoot(root.InsertNodesBefore(anchor, [guard]));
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
                Block(rewritten.WithLeadingTrivia(Space))
            )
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
