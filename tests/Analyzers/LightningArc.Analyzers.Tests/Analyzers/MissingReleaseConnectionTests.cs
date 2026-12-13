using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class MissingReleaseConnectionTests
{
    private const string Usings = """
        #nullable enable
        using System.Data.Common;
        using System.Threading.Tasks;
        using LightningArc.Data.ADO.Repositories;
        """;

    [Test]
    public async Task GetConnection_WithoutTryFinally_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var c = [|GetConnection()|];
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnectionAsync_WithFinallyLackingRelease_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public async Task DoWorkAsync()
                {
                    var c = await [|GetConnectionAsync()|];
                    try { }
                    finally { }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_WithFinallyCallingUnrelatedRelease_Reports()
    {
        const string code = $$"""
            {{Usings}}

            static class Helper
            {
                public static void ReleaseConnection(object? o) { }
            }

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var c = [|GetConnection()|];
                    try { }
                    finally { Helper.ReleaseConnection(c); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_WithProperTryFinallyRelease_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var c = GetConnection();
                    try { }
                    finally { ReleaseConnection(c); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_ForwardedViaArrowBody_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                protected DbConnection Forward() => GetConnection();
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_ForwardedViaReturn_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public DbConnection Forward()
                {
                    return GetConnection();
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnectionAsync_ForwardedViaReturnAwait_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public async Task<DbConnection> ForwardAsync()
                {
                    return await GetConnectionAsync();
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_ForwardedViaLocal_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public DbConnection Forward()
                {
                    var c = GetConnection();
                    return c;
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnectionAsync_ForwardedViaLocalAwait_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public async Task<DbConnection> ForwardAsync()
                {
                    var c = await GetConnectionAsync();
                    return c;
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_LocalUsedBeyondReturn_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public DbConnection Forward()
                {
                    var c = [|GetConnection()|];
                    System.Console.WriteLine(c);
                    return c;
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_OnNonRepositoryBaseType_NoDiagnostic()
    {
        const string code = """
            class Plain
            {
                public object GetConnection() => new object();

                public void DoWork()
                {
                    var c = GetConnection();
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_InConstructorBody_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository : RepositoryBase
            {
                public MyRepository()
                    : base((LightningArc.Data.ADO.Factories.IConnectionFactory)null!)
                {
                    var c = GetConnection();
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    // Documents a known deliberate limitation (GAP-9): the analyzer only looks for
    // ReleaseConnection within the same method body as the acquisition, so splitting
    // acquire and release across two methods still reports. This pins CURRENT
    // behavior; do not "fix" the analyzer to satisfy this test.
    [Test]
    public async Task GetConnection_ReleasedInDifferentMethod_StillReports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                private DbConnection? _c;

                public void Acquire()
                {
                    _c = [|GetConnection()|];
                }

                public void ReleaseIt()
                {
                    try { }
                    finally { ReleaseConnection(_c); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Two_Acquisitions_Only_First_Released_Reports_Second()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var a = GetConnection();
                    var b = [|GetConnection()|];
                    try { }
                    finally { ReleaseConnection(a); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Release_Of_Different_Local_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var a = [|GetConnection()|];
                    DbConnection? other = null;
                    try { }
                    finally { ReleaseConnection(other); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Both_Released_No_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var a = GetConnection();
                    var b = GetConnection();
                    try { }
                    finally
                    {
                        ReleaseConnection(a);
                        ReleaseConnection(b);
                    }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Assigned_Local_Released_No_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    DbConnection? a = null;
                    try { a = GetConnection(); }
                    finally { ReleaseConnection(a); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Assigned_Local_Not_Released_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    DbConnection? a = null;
                    DbConnection? other = null;
                    try { a = [|GetConnection()|]; }
                    finally { ReleaseConnection(other); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Parenthesized_And_NullForgiven_Release_No_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var a = GetConnection();
                    var b = GetConnection();
                    try { }
                    finally
                    {
                        ReleaseConnection((a));
                        ReleaseConnection(b!);
                    }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task ConfiguredAwait_Release_Of_Different_Local_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public async Task DoWorkAsync()
                {
                    var a = await [|GetConnectionAsync()|].ConfigureAwait(false);
                    DbConnection? other = null;
                    try { }
                    finally { ReleaseConnection(other); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnectionAsync_ForwardedViaReturnAwaitConfigured_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public async Task<DbConnection> ForwardAsync()
                {
                    return await GetConnectionAsync().ConfigureAwait(false);
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnectionAsync_ForwardedViaArrowAwaitConfigured_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public async Task<DbConnection> ForwardAsync() =>
                    await GetConnectionAsync().ConfigureAwait(false);
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnectionAsync_ForwardedViaLocalAwaitConfigured_NoDiagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public async Task<DbConnection> ForwardAsync()
                {
                    var c = await GetConnectionAsync().ConfigureAwait(false);
                    return c;
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Cast_Acquisition_Release_Of_Different_Local_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var a = (DbConnection)[|GetConnection()|];
                    DbConnection? other = null;
                    try { }
                    finally { ReleaseConnection(other); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task NullForgiven_Acquisition_Release_Of_Different_Local_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var a = [|GetConnection()|]!;
                    DbConnection? other = null;
                    try { }
                    finally { ReleaseConnection(other); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Parenthesized_Await_Acquisition_Release_Of_Different_Local_Reports()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public async Task DoWorkAsync()
                {
                    var a = (await [|GetConnectionAsync()|]);
                    DbConnection? other = null;
                    try { }
                    finally { ReleaseConnection(other); }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Cast_And_As_Release_No_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                public void DoWork()
                {
                    var a = GetConnection();
                    var b = GetConnection();
                    try { }
                    finally
                    {
                        ReleaseConnection((DbConnection)a);
                        ReleaseConnection(b as DbConnection);
                    }
                }
            }
            """;

        await AnalyzerVerifier<MissingReleaseConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    private const string Key = "LARC044.TryFinally";

    private static string Repository(string members) =>
        $$"""
            {{Usings}}

            class MyRepository() : RepositoryBase(null!)
            {
                private void Use(DbConnection c) { }

                private void Log() { }

            {{members}}
            }
            """;

    private static Task VerifyFixAsync(string members, string fixedMembers) =>
        CodeFixVerifier<
            MissingReleaseConnectionAnalyzer,
            MissingReleaseConnectionCodeFixProvider
        >.VerifyCodeFixAsync(Repository(members), Repository(fixedMembers), Key);

    private static Task<IReadOnlyList<string>> OfferedKeysAsync(string members) =>
        CodeFixProbe.GetOfferedKeysAsync<
            MissingReleaseConnectionAnalyzer,
            MissingReleaseConnectionCodeFixProvider
        >(Repository(members));

    private const string Unwrapped = """
            public void DoWork()
            {
                var c = [|GetConnection()|];
                Use(c);
                Use(c);
            }
        """;

    private const string Wrapped = """
            public void DoWork()
            {
                var c = GetConnection();
                try
                {
                    Use(c);
                    Use(c);
                }
                finally
                {
                    ReleaseConnection(c);
                }
            }
        """;

    [Test]
    public async Task Wrap_Following_Statements() => await VerifyFixAsync(Unwrapped, Wrapped);

    [Test]
    public async Task Wrap_Preserves_Crlf_Line_Endings() =>
        await CodeFixVerifier<
            MissingReleaseConnectionAnalyzer,
            MissingReleaseConnectionCodeFixProvider
        >.VerifyCodeFixAsync(
            Repository(Unwrapped).ReplaceLineEndings("\r\n"),
            Repository(Wrapped).ReplaceLineEndings("\r\n"),
            Key
        );

    [Test]
    public async Task Wrap_Preserves_Lf_Line_Endings() =>
        await CodeFixVerifier<
            MissingReleaseConnectionAnalyzer,
            MissingReleaseConnectionCodeFixProvider
        >.VerifyCodeFixAsync(
            Repository(Unwrapped).ReplaceLineEndings("\n"),
            Repository(Wrapped).ReplaceLineEndings("\n"),
            Key
        );

    [Test]
    public async Task Wrap_Async() =>
        await VerifyFixAsync(
            """
                public async Task DoWorkAsync()
                {
                    var c = await [|GetConnectionAsync()|];
                    Use(c);
                }
            """,
            """
                public async Task DoWorkAsync()
                {
                    var c = await GetConnectionAsync();
                    try
                    {
                        Use(c);
                    }
                    finally
                    {
                        ReleaseConnection(c);
                    }
                }
            """
        );

    [Test]
    public async Task Append_To_Existing_Finally() =>
        await VerifyFixAsync(
            """
                public void DoWork()
                {
                    var c = [|GetConnection()|];
                    try
                    {
                        Use(c);
                    }
                    finally
                    {
                        Log();
                    }
                }
            """,
            """
                public void DoWork()
                {
                    var c = GetConnection();
                    try
                    {
                        Use(c);
                    }
                    finally
                    {
                        Log();
                        ReleaseConnection(c);
                    }
                }
            """
        );

    [Test]
    public async Task Wrap_When_Returning_A_Value_Read_From_The_Connection() =>
        await VerifyFixAsync(
            """
                public string Database()
                {
                    var c = [|GetConnection()|];
                    using var command = c.CreateCommand();
                    var name = c.Database;
                    return name;
                }
            """,
            """
                public string Database()
                {
                    var c = GetConnection();
                    try
                    {
                        using var command = c.CreateCommand();
                        var name = c.Database;
                        return name;
                    }
                    finally
                    {
                        ReleaseConnection(c);
                    }
                }
            """
        );

    [Test]
    public async Task Not_Offered_When_Directives_Follow_The_Declaration()
    {
        IReadOnlyList<string> keys = await OfferedKeysAsync(
            """
                public void DoWork()
                {
                    var c = [|GetConnection()|];
            #if DEBUG
                    Use(c);
            #endif
                    Log();
                }
            """
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("var c = [|GetConnection()|];")]
    [Arguments("using var c = [|GetConnection()|]; Use(c);")]
    [Arguments("var c = [|GetConnection()|]; System.Action a = () => Use(c);")]
    [Arguments("var c = [|GetConnection()|]; void Later() => Use(c); Later();")]
    [Arguments("Use([|GetConnection()|]); Log();")]
    [Arguments("DbConnection c; c = [|GetConnection()|]; Use(c);")]
    [Arguments("DbConnection c = [|GetConnection()|], d = null!; Use(c);")]
    [Arguments("object c = [|GetConnection()|]; Log();")]
    [Arguments("var c = [|GetConnection()|]; Use(c); ReleaseConnection(c);")]
    [Arguments("var c = [|new MyRepository().GetConnection()|]; Use(c);")]
    [Arguments("Later(); var c = [|GetConnection()|]; Use(c); void Later() { }")]
    [Arguments("goto End; var c = [|GetConnection()|]; Use(c); End: Log();")]
    [Arguments("var c = [|GetConnection()|]; try { Use(c); } finally { throw new System.Exception(); }")]
    public async Task Not_Offered(string body)
    {
        IReadOnlyList<string> keys = await OfferedKeysAsync(
            "public void DoWork() { " + body + " }"
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("DbConnection M() { var c = [|GetConnection()|]; Use(c); return c; }")]
    [Arguments("DbCommand M() { var c = [|GetConnection()|]; return c.CreateCommand(); }")]
    [Arguments(
        "DbCommand M() { var c = [|GetConnection()|]; var x = c.CreateCommand(); return x; }"
    )]
    [Arguments("Task M() { var c = [|GetConnection()|]; return c.OpenAsync(); }")]
    [Arguments("void M() { var c = [|GetConnection()|]; c.OpenAsync(); }")]
    [Arguments("object M() { var c = [|GetConnection()|]; return new Holder(c); }")]
    [Arguments("Holder? f; void M() { var c = [|GetConnection()|]; f = new Holder(c); }")]
    [Arguments("DbConnection? f; void M() { var c = [|GetConnection()|]; f = c; }")]
    [Arguments(
        "void M(out DbConnection o) { var c = [|GetConnection()|]; Use(c); o = c; }"
    )]
    [Arguments(
        "System.Collections.Generic.IEnumerable<DbConnection> M() { var c = [|GetConnection()|]; yield return c; }"
    )]
    public async Task Not_Offered_When_Connection_Escapes(string member)
    {
        IReadOnlyList<string> keys = await OfferedKeysAsync(
            "class Holder(DbConnection c) { public DbConnection C => c; } " + member
        );

        await Assert.That(keys).IsEmpty();
    }
}
