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
/// Code fix for LARC002 - Wraps .Error access in a TryGetError check.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ResultErrorUnsafeAccessCodeFixProvider))]
[Shared]
public class ResultErrorUnsafeAccessCodeFixProvider : CodeFixProvider
{
    /// <summary>Equivalence key of the TryGetError wrap action.</summary>
    public const string TryGetErrorKey = "LARC002.TryGetError";

    private const string _title = "Use TryGetError instead";

    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        [ResultErrorUnsafeAccessAnalyzer.DiagnosticId];

    public sealed override FixAllProvider GetFixAllProvider() =>
        SequentialFixAll.Create("Error", CreateFixedDocument);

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
            "Error"
        );

        if (memberAccess == null)
        {
            return;
        }

        Document? fixedDocument = CreateFixedDocument(
            context.Document,
            root,
            model,
            memberAccess,
            TryGetErrorKey,
            context.CancellationToken
        );

        if (fixedDocument != null)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    title: _title,
                    createChangedDocument: _ => Task.FromResult(fixedDocument),
                    equivalenceKey: TryGetErrorKey
                ),
                diagnostics: context.Diagnostics
            );
        }
    }

    /// <summary>
    /// Wraps the statement reading <paramref name="memberAccess"/>, or returns null when the
    /// wrap must not be offered.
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

        if (statement == null || !WrapSafety.CanWrap(statement, memberAccess, model))
        {
            return null;
        }

        string name = FixerSyntax.UniqueLocalName(model, statement.SpanStart, "error");
        return Wrap(document, root, memberAccess, statement, name);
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

        // Build: result.TryGetError(out var error)
        InvocationExpressionSyntax tryGetErrorInvocation = InvocationExpression(
                MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    resultExpression.WithoutLeadingTrivia().WithoutTrailingTrivia(),
                    IdentifierName("TryGetError")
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
        ErrorAccessRewriter rewriter = new(memberAccess, name);
        StatementSyntax rewritten = (StatementSyntax)rewriter.Visit(statement);

        IfStatementSyntax ifStatement = IfStatement(
                tryGetErrorInvocation,
                Block(rewritten.WithoutLeadingTrivia())
            )
            .WithLeadingTrivia(statement.GetLeadingTrivia())
            .WithAdditionalAnnotations(Formatter.Annotation);

        SyntaxNode newRoot = root.ReplaceNode(statement, ifStatement);
        return document.WithSyntaxRoot(newRoot);
    }

    private class ErrorAccessRewriter(MemberAccessExpressionSyntax errorAccess, string name)
        : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitMemberAccessExpression(
            MemberAccessExpressionSyntax node
        ) =>
            node.Name.Identifier.ValueText == "Error"
            && node.Expression.IsEquivalentTo(errorAccess.Expression)
                ? IdentifierName(name)
                    .WithLeadingTrivia(node.GetLeadingTrivia())
                    .WithTrailingTrivia(node.GetTrailingTrivia())
                : base.VisitMemberAccessExpression(node);
    }
}
