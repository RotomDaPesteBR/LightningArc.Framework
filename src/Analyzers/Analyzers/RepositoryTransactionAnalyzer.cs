using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LightningArc.Analyzers;

/// <summary>
/// LARC041 - Detects when a repository method calls a database operation
/// without passing the 'Transaction' property from RepositoryBase.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class RepositoryTransactionAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "LARC041";
    public const string HelpLinkBase =
        "https://github.com/RotomDaPesteBR/LightningArc.Framework/blob/main/docs/analyzers/";

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Missing transaction in repository call",
        messageFormat: "Database operation '{0}' is called without passing the available 'Transaction' property. This may lead to operations running outside the intended transaction.",
        category: DiagnosticCategory.Reliability,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        customTags: DiagnosticCategory.EditAndContinueTags,
        helpLinkUri: HelpLinkBase + DiagnosticId + ".md"
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compilationContext =>
        {
            RepositoryTypeRecognizer recognizer = RepositoryTypeRecognizer.Resolve(
                compilationContext.Compilation
            );
            if (!recognizer.IsAvailable)
            {
                return;
            }

            compilationContext.RegisterSyntaxNodeAction(
                nodeContext => AnalyzeInvocation(nodeContext, recognizer),
                SyntaxKind.InvocationExpression
            );
        });
    }

    private static void AnalyzeInvocation(
        SyntaxNodeAnalysisContext context,
        RepositoryTypeRecognizer recognizer
    )
    {
        InvocationExpressionSyntax invocation = (InvocationExpressionSyntax)context.Node;

        // 1. Are we inside a RepositoryBase?
        var classDecl = invocation.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
        if (classDecl == null)
        {
            return;
        }

        var classSymbol = context.SemanticModel.GetDeclaredSymbol(classDecl);
        if (classSymbol == null || !recognizer.InheritsFromRepositoryBase(classSymbol))
        {
            return;
        }

        // 2. Is this a database operation (Dapper or DbConnection)?
        if (
            context.SemanticModel.GetSymbolInfo(invocation).Symbol is not IMethodSymbol methodSymbol
        )
        {
            return;
        }

        if (!DatabaseOperationRecognizer.IsDatabaseOperation(methodSymbol))
        {
            return;
        }

        // 3. Does it have a transaction parameter?
        if (DatabaseOperationRecognizer.FindTransactionParameter(methodSymbol) == null)
        {
            return;
        }

        // 4. Is the transaction argument provided?
        if (!DatabaseOperationRecognizer.IsTransactionArgumentProvided(invocation, methodSymbol))
        {
            // Only the method name is marked; the code fix finds the call in the additional
            // location.
            ExpressionSyntax name = invocation.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                ExpressionSyntax expression => expression,
            };
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Rule,
                    name.GetLocation(),
                    additionalLocations: [invocation.GetLocation()],
                    methodSymbol.Name
                )
            );
        }
    }
}
