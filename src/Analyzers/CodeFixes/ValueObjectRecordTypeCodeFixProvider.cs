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
using Microsoft.CodeAnalysis.FindSymbols;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LightningArc.Analyzers.CodeFixes;

[
    ExportCodeFixProvider(
        LanguageNames.CSharp,
        Name = nameof(ValueObjectRecordTypeCodeFixProvider)
    ),
    Shared
]
public class ValueObjectRecordTypeCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
        [ValueObjectRecordTypeAnalyzer.DiagnosticId];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (root == null)
        {
            return;
        }

        var diagnostic = context.Diagnostics.First();
        var diagnosticSpan = diagnostic.Location.SourceSpan;

        var declaration = root.FindToken(diagnosticSpan.Start)
            .Parent?.AncestorsAndSelf()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault();

        if (declaration == null)
        {
            return;
        }

        // GAP-8: withhold the class->record swap when the type hand-writes
        // equality or construction semantics — converting to a record would
        // silently change runtime behavior. Syntax-only check. Only true
        // `object`-equality overrides
        // withhold here: whether a typed `Equals(T)` (e.g. `IEquatable<T>`) is
        // record-compatible is checked against the symbol below.
        // Constructor-shape decision: both block-bodied (`{ ... }`, including
        // an empty block) and expression-bodied (`=> ...`) constructors count
        // as user-written bodies and withhold the fix. A declaration with
        // neither (e.g. an `extern`/partial stub) still offers the fix.
        // Initializers alone (`: this(...)` / `: base(...)`) do not exempt:
        // every legal in-source constructor with an initializer also carries
        // a body or arrow, so it is already guarded by the body check below.
        bool hasCustomEquality = declaration.Members.Any(m =>
            (m is MethodDeclarationSyntax md && IsObjectEqualsOverride(md))
            || (m is MethodDeclarationSyntax gh && IsParameterlessGetHashCodeOverride(gh))
            || (m is OperatorDeclarationSyntax od && od.OperatorToken.Text is "==" or "!=")
            || (m is ConstructorDeclarationSyntax cd && (cd.Body is not null || cd.ExpressionBody is not null)));
        // A primary constructor's parameters would become public record properties, with
        // Deconstruct and ToString entries the class never had.
        if (hasCustomEquality || declaration.ParameterList != null)
        {
            return;
        }

        // A record may only inherit from object or another record (CS8864), and a class can
        // never inherit from a record, so any other base class rules the swap out. Asked of
        // the symbol: the base list alone cannot tell a class from an interface, and another
        // partial declaration may be the one naming the base.
        var semanticModel = await context
            .Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);
        var symbol = semanticModel?.GetDeclaredSymbol(declaration, context.CancellationToken);
        if (symbol?.BaseType?.SpecialType != SpecialType.System_Object)
        {
            return;
        }

        // Only this declaration is rewritten, so other partial parts would still say
        // `class` (CS0261). Records also reserve some member names and constrain
        // `Equals(Self)`.
        if (
            symbol.DeclaringSyntaxReferences.Length > 1
            || HasReservedMember(symbol)
            || HasRejectedSelfEquals(symbol)
        )
        {
            return;
        }

        // A derived class cannot inherit from a record (CS8865).
        var derived = await SymbolFinder
            .FindDerivedClassesAsync(
                symbol,
                context.Document.Project.Solution,
                transitive: false,
                projects: null,
                cancellationToken: context.CancellationToken
            )
            .ConfigureAwait(false);
        if (derived.Any())
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: "Convert to record",
                createChangedDocument: c => ConvertToRecordAsync(context.Document, declaration, c),
                equivalenceKey: nameof(ValueObjectRecordTypeCodeFixProvider)
            ),
            diagnostic
        );
    }

    /// <summary>
    /// True when <paramref name="type"/> declares a member that collides with one a record
    /// synthesizes: any <c>Clone</c>, <c>EqualityContract</c> or <c>PrintMembers</c>, or a
    /// <c>ToString()</c>, <c>GetHashCode()</c> or <c>Equals(object)</c> that is not an
    /// override method. Other overloads of those three names are allowed.
    /// </summary>
    private static bool HasReservedMember(INamedTypeSymbol type) =>
        type.GetMembers()
            .Any(member =>
                member.Name switch
                {
                    "Clone" or "EqualityContract" or "PrintMembers" => true,
                    "ToString" or "GetHashCode" => member is not IMethodSymbol method
                        || method is { Arity: 0, Parameters.Length: 0, IsOverride: false },
                    "Equals" => member is not IMethodSymbol method
                        || method is { Arity: 0, Parameters.Length: 1, IsOverride: false }
                            && method.Parameters[0].Type.SpecialType == SpecialType.System_Object,
                    _ => false,
                }
            );

    /// <summary>
    /// True when <paramref name="type"/> declares an <c>Equals(Self)</c> that a record would
    /// reject in place of its synthesized one: it must be a public instance method returning
    /// <c>bool</c> (CS8873, CS8877, CS8874), and overridable unless the type is sealed
    /// (CS8872).
    /// </summary>
    private static bool HasRejectedSelfEquals(INamedTypeSymbol type) =>
        type.GetMembers("Equals")
            .OfType<IMethodSymbol>()
            .Any(method =>
                method is { Arity: 0, Parameters.Length: 1 }
                && method.Parameters[0].RefKind == RefKind.None
                && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, type)
                && (
                    method.DeclaredAccessibility != Accessibility.Public
                    || method.IsStatic
                    || method.ReturnType.SpecialType != SpecialType.System_Boolean
                    || !(type.IsSealed || method.IsVirtual || method.IsAbstract)
                )
            );

    /// <summary>
    /// True for an <c>Equals(object[?])</c> override: the signature a record
    /// would synthesize. Typed overloads (<c>Equals(T)</c>) are
    /// record-compatible and do not withhold the fix.
    /// </summary>
    private static bool IsObjectEqualsOverride(MethodDeclarationSyntax md) =>
        md.Identifier.Text == "Equals"
        && md.Modifiers.Any(SyntaxKind.OverrideKeyword)
        && md.ParameterList?.Parameters is { Count: 1 } parameters
        && parameters[0].Type?.ToString() is "object" or "object?";

    /// <summary>
    /// True for a parameterless <c>GetHashCode()</c> override: the signature a
    /// record would synthesize.
    /// </summary>
    private static bool IsParameterlessGetHashCodeOverride(MethodDeclarationSyntax md) =>
        md.Identifier.Text == "GetHashCode"
        && md.Modifiers.Any(SyntaxKind.OverrideKeyword)
        && md.ParameterList?.Parameters.Count == 0;

    private static async Task<Document> ConvertToRecordAsync(
        Document document,
        ClassDeclarationSyntax classDeclaration,
        CancellationToken cancellationToken
    )
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root == null)
        {
            return document;
        }

        // Create a record declaration from the class declaration
        var recordDeclaration = RecordDeclaration(
            classDeclaration.AttributeLists,
            classDeclaration.Modifiers,
            Token(SyntaxKind.RecordKeyword),
            classDeclaration.Identifier,
            classDeclaration.TypeParameterList,
            classDeclaration.ParameterList,
            classDeclaration.BaseList,
            classDeclaration.ConstraintClauses,
            classDeclaration.OpenBraceToken,
            classDeclaration.Members,
            classDeclaration.CloseBraceToken,
            classDeclaration.SemicolonToken
        );

        var newRoot = root.ReplaceNode(classDeclaration, recordDeclaration);
        return document.WithSyntaxRoot(newRoot);
    }
}
