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

    // Members shared by the fixtures below.
    private const string Support = """
        class Cache
        {
            public void Store(object o) { }
        }

        class Cmd : System.IDisposable
        {
            public Cmd() { }
            public Cmd(string sql, DbConnection c) => Connection = c;
            public DbConnection? Connection { get; set; }
            public int ExecuteNonQuery() => 0;
            public void Dispose() { }
        }

        class Wrapper
        {
            private readonly DbConnection _c;
            public Wrapper(DbConnection c) => _c = c;
            public string Name => _c.Database;
        }

        static class Helper
        {
            public static void Run(DbConnection c) { }
            public static Wrapper Wrap(DbConnection c) => new(c);
            public static void Swap(ref DbConnection c) { }
            public static void Make(DbConnection c, out int n) => n = 0;
        }

        private readonly Cache _cache = new();
        private Cache Shared { get; } = new();
        private DbConnection _shared = null!;
        private Cmd _command = new();
        private Cmd[] _commands = [];


        """;

    private static Task<IReadOnlyList<string>> OfferedKeysWithSupportAsync(string member) =>
        CodeFixProbe.GetOfferedKeysAsync<
            MissingReleaseConnectionAnalyzer,
            MissingReleaseConnectionCodeFixProvider
        >(
            Repository(Support + member)
                + " static class Ext { public static void Ping(this DbConnection c, string s) { } }"
        );

    [Test]
    // In-flight tasks.
    [Arguments(
        "void M() { var t = new System.Collections.Generic.List<Task>(); var c = [|GetConnection()|]; t.Add(c.OpenAsync()); }"
    )]
    [Arguments("void M() { var c = [|GetConnection()|]; var t = c.OpenAsync(); Log(); }")]
    [Arguments("void M() { var c = [|GetConnection()|]; c?.OpenAsync(); }")]
    [Arguments("void M() { var c = [|GetConnection()|]; c.OpenAsync().ConfigureAwait(false); }")]
    [Arguments("void M() { var c = [|GetConnection()|]; Task.WhenAny(c.OpenAsync()).Wait(); }")]
    // Calls that may keep the value.
    [Arguments("void M() { var c = [|GetConnection()|]; _cache.Store(c); }")]
    [Arguments("void M() { var c = [|GetConnection()|]; this._cache?.Store(c); }")]
    [Arguments("void M() { var c = [|GetConnection()|]; Shared.Store(c.CreateCommand()); }")]
    [Arguments("void M(Cache cache) { var c = [|GetConnection()|]; cache.Store(c); }")]
    [Arguments(
        "void M() { var l = new System.Collections.Generic.List<DbConnection>(); var c = [|GetConnection()|]; l.Add(c); }"
    )]
    [Arguments(
        "object M() { var c = [|GetConnection()|]; var l = new System.Collections.Generic.List<DbConnection>(); l.Add(c); return l; }"
    )]
    [Arguments(
        "void M() { var l = new System.Collections.Generic.List<DbConnection>(); var c = [|GetConnection()|]; l.AddRange(new[] { c }); }"
    )]
    [Arguments(
        "void M() { var q = new System.Collections.Generic.Queue<DbConnection>(); var c = [|GetConnection()|]; q.Enqueue(c); }"
    )]
    [Arguments(
        "void M() { var q = new System.Collections.Generic.Stack<DbConnection>(); var c = [|GetConnection()|]; q.Push(c); }"
    )]
    [Arguments(
        "void M() { var l = new System.Collections.Generic.List<DbConnection>(); var c = [|GetConnection()|]; l.Insert(0, c); }"
    )]
    [Arguments(
        "void M() { var d = new System.Collections.Generic.Dictionary<int, DbConnection>(); var c = [|GetConnection()|]; d.TryAdd(0, c); }"
    )]
    [Arguments(
        "void M() { var a = new System.Collections.Generic.List<DbConnection> { null! }; var c = [|GetConnection()|]; SetCurrent(c); } void SetCurrent(DbConnection c) { }"
    )]
    [Arguments("void M() { var c = [|GetConnection()|]; Helper.Make(c, out var n); }")]
    // Aliases introduced by patterns and foreach.
    [Arguments(
        "DbCommand? M() { var c = [|GetConnection()|]; if (c.CreateCommand() is { } x) return x; return null; }"
    )]
    [Arguments(
        "DbCommand? M() { var c = [|GetConnection()|]; if (c.CreateCommand() is var x) return x; return null; }"
    )]
    [Arguments(
        "DbConnection? M() { var c = [|GetConnection()|]; foreach (var x in new[] { c }) return x; return null; }"
    )]
    [Arguments(
        "DbCommand? M() { var c = [|GetConnection()|]; switch (c.CreateCommand()) { case { } x: return x; } return null; }"
    )]
    // Wrappers.
    [Arguments("object M() { var c = [|GetConnection()|]; return Helper.Wrap(c); }")]
    // Reassignment.
    [Arguments("void M() { var c = [|GetConnection()|]; Use(c); c = _shared; }")]
    [Arguments("void M() { var c = [|GetConnection()|]; Use(c); c = null!; }")]
    [Arguments("void M() { var c = [|GetConnection()|]; Helper.Swap(ref c); }")]
    // Member assignments on objects that are not local to the wrapped statements.
    [Arguments("void M() { var c = [|GetConnection()|]; _command.Connection = c; }")]
    [Arguments("void M() { var x = new Cmd(); var c = [|GetConnection()|]; x.Connection = c; }")]
    [Arguments(
        "object M() { var c = [|GetConnection()|]; var x = new Cmd(); x.Connection = c; return x; }"
    )]
    [Arguments("void M() { var c = [|GetConnection()|]; _command = new Cmd { Connection = c }; }")]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; System.GC.KeepAlive(new Cmd { Connection = c }); }"
    )]
    // The member assigned to may belong to an object that outlives the statements.
    [Arguments(
        "void M() { var c = [|GetConnection()|]; var x = _command; x.Connection = c; }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; foreach (var x in _commands) x.Connection = c; }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; var x = new Cmd(); x = _command; x.Connection = c; }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; foreach (var x in new[] { new Cmd() }) x.Connection = c; }"
    )]
    public async Task Not_Offered_When_Connection_May_Still_Be_Used(string member)
    {
        IReadOnlyList<string> keys = await OfferedKeysWithSupportAsync(member);

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments(
        "async Task M() { var c = [|GetConnection()|]; await c.OpenAsync(); await c.OpenAsync().ConfigureAwait(false); }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; c.OpenAsync().Wait(); c.OpenAsync().GetAwaiter().GetResult(); c.OpenAsync().ConfigureAwait(false).GetAwaiter().GetResult(); }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; var n = c.CreateCommand().ExecuteScalarAsync().Result; }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; Use(c); this.Use(c); Helper.Run(c); c.Ping(\"x\"); }"
    )]
    [Arguments("void M() { var c = [|GetConnection()|]; _cache.Store(c.Database); }")]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; using var x = c.CreateCommand(); x.Connection = c; x.ExecuteNonQuery(); }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; using var x = new Cmd { Connection = c }; x.ExecuteNonQuery(); }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; Cmd x; x = new Cmd { Connection = c }; x.ExecuteNonQuery(); }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; using var x = new Cmd(\"x\", c); x.ExecuteNonQuery(); }"
    )]
    [Arguments(
        "void M() { var c = [|GetConnection()|]; var x = c.CreateCommand(); x.Connection = c; }"
    )]
    [Arguments("void M() { var c = [|GetConnection()|]; var x = new Cmd(); x.Connection = c; }")]
    [Arguments("void M() { var c = [|GetConnection()|]; Cmd x = new(); x.Connection = c; }")]
    public async Task Offered_When_Connection_Is_Done_With_By_The_End(string member)
    {
        IReadOnlyList<string> keys = await OfferedKeysWithSupportAsync(member);

        await Assert.That(keys).Contains(Key);
    }
}
