using System.Linq;
using System.Threading;
using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class ValueObjectRecordTypeTests
{
    private const string Usings = """
        using LightningArc.Primitives;
        """;

    [Test]
    public async Task Class_Implementing_IValueObject_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class [|MyValueObject|] : IValueObject<string>
            {
                public string Value => "test";
            }
            """;

        await AnalyzerVerifier<ValueObjectRecordTypeAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Record_Implementing_IValueObject_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public record MyValueObject(string Value) : IValueObject<string>;
            """;

        await AnalyzerVerifier<ValueObjectRecordTypeAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Class_Implementing_IValueObject_CodeFix_Should_Convert_To_Record()
    {
        const string code = $$"""
            {{Usings}}

            public class [|MyValueObject|] : IValueObject<string>
            {
                public string Value => "test";
            }
            """;

        const string fixedCode = $$"""
            {{Usings}}

            public record MyValueObject : IValueObject<string>
            {
                public string Value => "test";
            }
            """;

        await CodeFixVerifier<
            ValueObjectRecordTypeAnalyzer,
            ValueObjectRecordTypeCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Class_Has_Base_Class()
    {
        const string code = $$"""
            {{Usings}}

            public class Base { }

            public class [|MyValueObject|] : Base, IValueObject<string>
            {
                public string Value => "x";
            }
            """;

        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            ValueObjectRecordTypeAnalyzer,
            ValueObjectRecordTypeCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Fix_Not_Offered_When_Class_Is_Partial_With_Other_Parts()
    {
        const string code = $$"""
            {{Usings}}

            public partial class [|MyValueObject|] : IValueObject<string>
            {
                public string Value => "x";
            }

            public partial class MyValueObject { }
            """;

        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            ValueObjectRecordTypeAnalyzer,
            ValueObjectRecordTypeCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Fix_Not_Offered_When_Class_Has_Derived_Class()
    {
        const string code = $$"""
            {{Usings}}

            public class [|MyValueObject|] : IValueObject<string>
            {
                public string Value => "x";
            }

            public class Derived : MyValueObject { }
            """;

        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            ValueObjectRecordTypeAnalyzer,
            ValueObjectRecordTypeCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task CodeFix_With_Diagnostic_Outside_Any_Class_Offers_No_Fix_Without_Throwing()
    {
        // Regression pin (renumbering fix): the provider looked up the enclosing
        // class with .First(), so the subsequent null check was dead code and an
        // unmatched span threw InvalidOperationException instead of declining.
        // Note: CodeFixVerifier cannot express "diagnostic present, no fix
        // offered" (it fails when no fix is registered), so the provider is
        // driven directly with a diagnostic whose span sits outside any class.
        // Reverting to .First() throws here and fails.
        const string source = "// no types declared here\n";

        using AdhocWorkspace workspace = new();
        Document document = workspace
            .AddProject("Pins", LanguageNames.CSharp)
            .AddDocument("Pin.cs", source);

        SyntaxTree? tree = await document.GetSyntaxTreeAsync(CancellationToken.None);
        await Assert.That(tree).IsNotNull();

        Diagnostic diagnostic = Diagnostic.Create(
            ValueObjectRecordTypeAnalyzer.Rule,
            Location.Create(tree!, new TextSpan(0, 0))
        );

        int fixesOffered = 0;
        var context = new CodeFixContext(
            document,
            diagnostic,
            (action, diagnostics) => fixesOffered++,
            CancellationToken.None
        );

        await new ValueObjectRecordTypeCodeFixProvider().RegisterCodeFixesAsync(context);

        await Assert.That(fixesOffered).IsEqualTo(0);
    }

    [Test]
    public async Task CodeFix_With_Equals_Override_Offers_No_Fix()
    {
        const string source = """
            public class MyValueObject
            {
                public string Value => "test";
                public override bool Equals(object? obj) => obj is MyValueObject other && other.Value == Value;
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task CodeFix_With_GetHashCode_Override_Offers_No_Fix()
    {
        const string source = """
            public class MyValueObject
            {
                public string Value => "test";
                public override int GetHashCode() => Value.GetHashCode();
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task CodeFix_With_Equality_Operators_Offers_No_Fix()
    {
        const string source = """
            public class MyValueObject
            {
                public string Value => "test";
                public static bool operator ==(MyValueObject a, MyValueObject b) => true;
                public static bool operator !=(MyValueObject a, MyValueObject b) => false;
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task CodeFix_With_Constructor_Body_Offers_No_Fix()
    {
        const string source = """
            public class MyValueObject
            {
                public MyValueObject() { Value = "test"; }
                public string Value { get; }
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    [Arguments("public record R { public bool Equals(R? other) => true; }", "CS8872")]
    [Arguments("public sealed record R { bool Equals(R? other) => true; }", "CS8873")]
    [Arguments("public sealed record R { public static bool Equals(R? other) => true; }", "CS8877")]
    [Arguments("public sealed record R { public int Equals(R? other) => 0; }", "CS8874")]
    [Arguments("public record R { public void Clone() { } }", "CS8859")]
    [Arguments("public record R { public int Clone { get; } }", "CS8859")]
    [Arguments("public record R { public class Clone { } }", "CS8859")]
    [Arguments("public record R { public int EqualityContract { get; } }", "CS8875")]
    [Arguments("public record R { public bool PrintMembers(System.Text.StringBuilder b) => true; }", "CS8875")]
    [Arguments("public record R { public new string ToString() => \"\"; }", "CS8869")]
    [Arguments("public record R { public string ToString = \"\"; }", "CS0102")]
    [Arguments("public record R { public new int GetHashCode() => 0; }", "CS8869")]
    [Arguments("public record R { public new bool Equals(object? o) => true; }", "CS0111")]
    public async Task Record_Rejects_The_Shapes_The_Fix_Withholds(string source, string errorId)
    {
        // Pins the compiler rules behind the "not offered" cases below.
        CSharpCompilation compilation = CSharpCompilation.Create(
            "RecordRules",
            [CSharpSyntaxTree.ParseText("#nullable enable\n" + source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        IEnumerable<string> errorIds = compilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id);

        await Assert.That(errorIds).Contains(errorId);
    }

    [Test]
    [Arguments("public class Vo { public bool Equals(Vo other) => true; }")]
    [Arguments("public class Vo { public bool Equals(Vo? other) => true; }")]
    [Arguments("public sealed class Vo { bool Equals(Vo? other) => true; }")]
    [Arguments("public sealed class Vo { public static bool Equals(Vo? other) => true; }")]
    [Arguments("public sealed class Vo { public int Equals(Vo? other) => 0; }")]
    [Arguments("public class Vo<T> { public bool Equals(Vo<T>? other) => true; }")]
    [Arguments("public class Vo { public void Clone() { } }")]
    [Arguments("public class Vo { public int Clone { get; } }")]
    [Arguments("public class Vo { public class Clone { } }")]
    public async Task CodeFix_Offers_No_Fix_When_Record_Would_Reject_A_Member(string source)
    {
        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    [Arguments("public class Vo { public int EqualityContract { get; } }")]
    [Arguments("public class Vo { public void PrintMembers() { } }")]
    [Arguments("public class Vo { public new string ToString() => \"\"; }")]
    [Arguments("public class Vo { public string ToString = \"\"; }")]
    [Arguments("public class Vo { public new int GetHashCode() => 0; }")]
    [Arguments("public class Vo { public new bool Equals(object? o) => true; }")]
    public async Task CodeFix_Offers_No_Fix_For_Reserved_Record_Members(string source)
    {
        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task CodeFix_With_Primary_Constructor_Offers_No_Fix()
    {
        // A record would turn the parameter into a public property, add Deconstruct
        // and print it from ToString.
        const string source = """
            public class Money(decimal amount)
            {
                public decimal Value => amount;
            }
            """;

        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    [Arguments("public class Vo { public override string ToString() => \"\"; }")]
    [Arguments("public class Vo { public string ToString(string format) => format; }")]
    public async Task CodeFix_With_Compatible_ToString_Offers_Fix(string source)
    {
        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(1);
    }

    [Test]
    [Arguments("public sealed class Vo { public bool Equals(Vo? other) => true; }")]
    [Arguments("public class Vo { public virtual bool Equals(Vo? other) => true; }")]
    [Arguments("public sealed class Vo<T> { public bool Equals(Vo<T>? other) => true; }")]
    [Arguments(
        "public sealed class Vo : System.IEquatable<Vo> { bool System.IEquatable<Vo>.Equals(Vo? other) => true; }"
    )]
    public async Task CodeFix_With_Typed_Equals_Offers_No_Fix(string source)
    {
        // A record would accept these, but would generate GetHashCode from the fields
        // while equality stayed hand-written, so equal values could hash differently.
        await Assert.That(await CountFixesOfferedAsync(source)).IsEqualTo(0);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Derived_Class_Is_In_Another_File()
    {
        await Assert
            .That(
                await CountFixesOfferedAsync(
                    "public class Vo { }",
                    secondFile: "public class Derived : Vo { }"
                )
            )
            .IsEqualTo(0);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Derived_Class_Is_In_Referencing_Project()
    {
        await Assert
            .That(
                await CountFixesOfferedAsync(
                    "public class Vo { }",
                    referencingProject: "public class Derived : Vo { }"
                )
            )
            .IsEqualTo(0);
    }

    [Test]
    public async Task Fix_Not_Offered_When_Generic_Class_Has_Derived_Class()
    {
        const string code = $$"""
            {{Usings}}

            public class [|MyValueObject|]<T> : IValueObject<T>
            {
                public T Value => default!;
            }

            public class Derived : MyValueObject<int> { }
            """;

        IReadOnlyList<string> keys = await CodeFixProbe.GetOfferedKeysAsync<
            ValueObjectRecordTypeAnalyzer,
            ValueObjectRecordTypeCodeFixProvider
        >(code);

        await Assert.That(keys).IsEmpty();
    }

    private static async Task<int> CountFixesOfferedAsync(
        string source,
        string? secondFile = null,
        string? referencingProject = null
    )
    {
        // GAP-8 guard pins: the diagnostic still fires on these types, but the
        // provider must decline to offer the class->record swap. Drive the
        // provider directly with a diagnostic on the class identifier, since
        // CodeFixVerifier cannot express "diagnostic present, no fix offered".
        using AdhocWorkspace workspace = new();
        // The core library reference lets the provider resolve the base type as object.
        MetadataReference core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        CSharpCompilationOptions options = new(OutputKind.DynamicallyLinkedLibrary);
        Project project = workspace
            .AddProject("Guards", LanguageNames.CSharp)
            .WithCompilationOptions(options)
            .AddMetadataReference(core);
        Document document = project.AddDocument("Guard.cs", source);
        Solution solution = document.Project.Solution;

        if (secondFile != null)
        {
            solution = document.Project.AddDocument("Second.cs", secondFile).Project.Solution;
        }

        if (referencingProject != null)
        {
            Project other = solution
                .AddProject("Consumer", "Consumer", LanguageNames.CSharp)
                .WithCompilationOptions(options)
                .AddMetadataReference(core)
                .AddProjectReference(new ProjectReference(project.Id));
            solution = other.AddDocument("Consumer.cs", referencingProject).Project.Solution;
        }

        // A "not offered" result only means something if the fixture compiles.
        foreach (Project candidate in solution.Projects)
        {
            Compilation? compilation = await candidate.GetCompilationAsync(CancellationToken.None);
            await Assert
                .That(
                    compilation!
                        .GetDiagnostics()
                        .Where(d => d.Severity == DiagnosticSeverity.Error)
                )
                .IsEmpty();
        }

        document = solution.GetDocument(document.Id)!;

        SyntaxTree? tree = await document.GetSyntaxTreeAsync(CancellationToken.None);
        await Assert.That(tree).IsNotNull();

        var root = await tree!.GetRootAsync(CancellationToken.None);
        var classDeclaration = root.DescendantNodes().OfType<ClassDeclarationSyntax>().First();

        Diagnostic diagnostic = Diagnostic.Create(
            ValueObjectRecordTypeAnalyzer.Rule,
            Location.Create(tree, classDeclaration.Identifier.Span)
        );

        int fixesOffered = 0;
        var context = new CodeFixContext(
            document,
            diagnostic,
            (action, diagnostics) => fixesOffered++,
            CancellationToken.None
        );

        await new ValueObjectRecordTypeCodeFixProvider().RegisterCodeFixesAsync(context);

        return fixesOffered;
    }
}
