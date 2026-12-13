using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class RepositoryNeverUsesTransactionTests
{
    private const string Usings = """
        using System.Data;
        using System.Data.Common;
        using System.Threading.Tasks;
        using LightningArc.Data.ADO.Repositories;
        using Dapper;
        """;

    [Test]
    public async Task Repository_With_Db_Calls_And_No_Transaction_Reference_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class [|MyRepository|] : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.QueryAsync<int>("SELECT 1");
                    await conn.ExecuteAsync("UPDATE t SET x = 1");
                    var single = conn.QuerySingle<int>("SELECT 1");
                }
            }
            """;

        await AnalyzerVerifier<RepositoryNeverUsesTransactionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Repository_With_Transaction_Reference_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.QueryAsync<int>("SELECT 1", transaction: Transaction);
                    await conn.ExecuteAsync("UPDATE t SET x = 1");
                }
            }
            """;

        await AnalyzerVerifier<RepositoryNeverUsesTransactionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Abstract_Repository_With_Db_Calls_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public abstract class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.QueryAsync<int>("SELECT 1");
                }
            }
            """;

        await AnalyzerVerifier<RepositoryNeverUsesTransactionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Repository_With_No_Db_Calls_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public void DoWork()
                {
                }
            }
            """;

        await AnalyzerVerifier<RepositoryNeverUsesTransactionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Non_Repository_Class_With_Db_Calls_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class PlainService
            {
                public async Task DoWork(IDbConnection conn)
                {
                    await conn.QueryAsync<int>("SELECT 1");
                }
            }
            """;

        await AnalyzerVerifier<RepositoryNeverUsesTransactionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    private const string FixUsings = RepositoryTransactionTests.FixUsings;

    private const string Stub = RepositoryTransactionTests.Stub;

    // Wraps one or more repository declarations into a fixture with the Dapper-shaped stub.
    private static string Fixture(string types) =>
        $$"""
            {{FixUsings}}

            {{Stub}}

            {{types}}
            """;

    private static string Repository(string declaredName, string members) =>
        $$"""
            public class {{declaredName}} : RepositoryBase
            {
                public {{declaredName.Trim('[', '|', ']')}}(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                {{members}}
            }
            """;

    private static Task VerifyFixAsync(string source, string fixedSource) =>
        CodeFixVerifier<
            RepositoryNeverUsesTransactionAnalyzer,
            RepositoryNeverUsesTransactionCodeFixProvider
        >.VerifyCodeFixAsync(source, fixedSource);

    private static Task<IReadOnlyList<string>> GetOfferedKeysAsync(string source) =>
        CodeFixProbe.GetOfferedKeysAsync<
            RepositoryNeverUsesTransactionAnalyzer,
            RepositoryNeverUsesTransactionCodeFixProvider
        >(source);

    [Test]
    public async Task Fix_Adds_Transaction_To_All_Calls()
    {
        await VerifyFixAsync(
            Fixture(Repository("[|MyRepository|]", """
                public async Task DoWork(IDbConnection conn)
                    {
                        await conn.QueryAsync("SELECT 1");
                        await conn.QueryAsync("SELECT 2");
                    }
                """)),
            Fixture(Repository("MyRepository", """
                public async Task DoWork(IDbConnection conn)
                    {
                        await conn.QueryAsync("SELECT 1", transaction: Transaction);
                        await conn.QueryAsync("SELECT 2", transaction: Transaction);
                    }
                """))
        );
    }

    [Test]
    public async Task Fix_Skips_Calls_Already_Passing_A_Transaction()
    {
        await VerifyFixAsync(
            Fixture(Repository("[|MyRepository|]", """
                public async Task DoWork(IDbConnection conn)
                    {
                        await conn.QueryAsync("SELECT 1", transaction: null);
                        await conn.QueryAsync("SELECT 2");
                    }
                """)),
            Fixture(Repository("MyRepository", """
                public async Task DoWork(IDbConnection conn)
                    {
                        await conn.QueryAsync("SELECT 1", transaction: null);
                        await conn.QueryAsync("SELECT 2", transaction: Transaction);
                    }
                """))
        );
    }

    [Test]
    public async Task Fix_Skips_Calls_That_Cannot_Use_The_Field()
    {
        await VerifyFixAsync(
            Fixture(Repository("[|MyRepository|]", """
                public static Task Ping(IDbConnection conn) => conn.QueryAsync("SELECT 1");

                    public Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 2");
                """)),
            Fixture(Repository("MyRepository", """
                public static Task Ping(IDbConnection conn) => conn.QueryAsync("SELECT 1");

                    public Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 2", transaction: Transaction);
                """))
        );
    }

    [Test]
    public async Task FixAll_Two_Repositories_In_One_Document()
    {
        const string members = """public Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 1");""";
        const string fixedMembers =
            """public Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 1", transaction: Transaction);""";

        await VerifyFixAsync(
            Fixture(Repository("[|First|]", members) + "\n\n" + Repository("[|Second|]", members)),
            Fixture(Repository("First", fixedMembers) + "\n\n" + Repository("Second", fixedMembers))
        );
    }

    [Test]
    public async Task Offers_The_Pass_Transaction_Everywhere_Action()
    {
        var keys = await GetOfferedKeysAsync(
            Fixture(Repository("MyRepository", """public Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 1");"""))
        );

        await Assert.That(keys).IsEquivalentTo(["LARC045.PassTransactionEverywhere"]);
    }

    [Test]
    public async Task Fix_Keeps_Edits_Of_Nested_Calls()
    {
        const string members =
            """public Task Load(IDbConnection conn) => conn.QueryAsync(conn.QueryAsync("SELECT 1").Status.ToString());""";
        const string fixedMembers =
            """public Task Load(IDbConnection conn) => conn.QueryAsync(conn.QueryAsync("SELECT 1", transaction: Transaction).Status.ToString(), transaction: Transaction);""";

        await VerifyFixAsync(
            Fixture(Repository("[|MyRepository|]", members)),
            Fixture(Repository("MyRepository", fixedMembers))
        );
    }

    [Test]
    public async Task FixAll_Nested_Repository_Adds_Transaction_Once()
    {
        const string outerCall = """public Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 1");""";
        const string fixedOuterCall =
            """public Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 1", transaction: Transaction);""";

        await VerifyFixAsync(
            Fixture(Repository("[|Outer|]", outerCall + "\n\n" + Repository("[|Inner|]", outerCall))),
            Fixture(Repository("Outer", fixedOuterCall + "\n\n" + Repository("Inner", fixedOuterCall)))
        );
    }

    [Test]
    // Every call already passes something.
    [Arguments("""public Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 1", transaction: null);""")]
    // The instance field is unreachable from a static method.
    [Arguments("""public static Task Load(IDbConnection conn) => conn.QueryAsync("SELECT 1");""")]
    // A local shadows the inherited field.
    [Arguments("""public void Load(IDbConnection conn) { DbTransaction? Transaction = null; conn.QueryAsync("SELECT 1"); _ = Transaction; }""")]
    public async Task No_Eligible_Call_Should_Not_Offer_A_Fix(string members)
    {
        var keys = await GetOfferedKeysAsync(Fixture(Repository("MyRepository", members)));

        await Assert.That(keys).IsEmpty();
    }

    // A second stub without a transaction parameter, a factory import and a minimal connection
    // that can be created with "new".
    private static string ForeignFixture(string members) =>
        $$"""
            {{FixUsings}}
            using LightningArc.Data.ADO.Factories;

            {{Stub}}

            public static class NoTransactionStubs
            {
                public static Task ExecuteAsync(this IDbConnection connection, string sql) => Task.CompletedTask;
            }

            #nullable disable
            public class FakeConnection : IDbConnection
            {
                public string ConnectionString { get; set; }
                public int ConnectionTimeout => 0;
                public string Database => "";
                public ConnectionState State => ConnectionState.Open;
                public IDbTransaction BeginTransaction() => null;
                public IDbTransaction BeginTransaction(IsolationLevel il) => null;
                public void ChangeDatabase(string databaseName) {}
                public void Close() {}
                public IDbCommand CreateCommand() => null;
                public void Open() {}
                public void Dispose() {}
            }
            #nullable enable

            {{members}}
            """;

    private static string ForeignRepository(string declaredName, string members) =>
        Repository(
            declaredName,
            $$"""
            protected readonly IConnectionFactory _other = null!;
                protected readonly IDbConnection _shared = new FakeConnection();

                {{members}}
            """
        );

    [Test]
    [Arguments("var other = GetConnection(_other);")]
    [Arguments("using var other = new FakeConnection();")]
    [Arguments("var other = _other?.GetConnection();")]
    public async Task Fix_Skips_Calls_On_A_Foreign_Connection(string declaration)
    {
        string source = $$"""
            public async Task Load(IDbConnection conn)
                {
                    {{declaration}}
                    await other!.QueryAsync("SELECT 1");
                    await conn.QueryAsync("SELECT 2");
                }
            """;

        await VerifyFixAsync(
            ForeignFixture(ForeignRepository("[|MyRepository|]", source)),
            ForeignFixture(
                ForeignRepository(
                    "MyRepository",
                    source.Replace("\"SELECT 2\"", "\"SELECT 2\", transaction: Transaction")
                )
            )
        );
    }

    [Test]
    public async Task Fix_Skips_Calls_Without_A_Transaction_Parameter()
    {
        const string source = """
            public async Task Load(IDbConnection conn)
                {
                    await conn.ExecuteAsync("DELETE");
                    await conn.QueryAsync("SELECT 2");
                }
            """;

        await VerifyFixAsync(
            ForeignFixture(ForeignRepository("[|MyRepository|]", source)),
            ForeignFixture(
                ForeignRepository(
                    "MyRepository",
                    source.Replace("\"SELECT 2\"", "\"SELECT 2\", transaction: Transaction")
                )
            )
        );
    }

    [Test]
    [Arguments("""var c = GetConnection(_other); c.QueryAsync("x");""")]
    [Arguments("""var c = await GetConnectionAsync(_other).ConfigureAwait(false); await c.QueryAsync("x");""")]
    [Arguments("""new FakeConnection().QueryAsync("x");""")]
    [Arguments("""IDbConnection c = new FakeConnection(); c.QueryAsync("x");""")]
    [Arguments("""_other.GetConnection().QueryAsync("x");""")]
    [Arguments("""_shared.QueryAsync("x");""")]
    [Arguments("""this._shared?.QueryAsync("x");""")]
    [Arguments("""var c = conn; c = GetConnection(_other); c.QueryAsync("x");""")]
    [Arguments("""var a = GetConnection(_other); var b = a; b.QueryAsync("x");""")]
    [Arguments("""IDbConnection? c = null; c ??= new FakeConnection(); c.QueryAsync("x");""")]
    [Arguments("""var (c, k) = (new FakeConnection(), 1); c.QueryAsync("x");""")]
    [Arguments("""var c = n > 0 ? conn : new FakeConnection(); c.QueryAsync("x");""")]
    [Arguments("""DbStubs.QueryAsync(_shared, "x");""")]
    [Arguments("""DbStubs.QueryAsync(sql: "x", connection: GetConnection(_other));""")]
    [Arguments("""var c = _other?.GetConnection(); c!.QueryAsync("x");""")]
    [Arguments("""(_other?.GetConnection() ?? conn).QueryAsync("x");""")]
    public async Task Foreign_Connection_Should_Not_Offer_A_Fix(string body)
    {
        var keys = await GetOfferedKeysAsync(
            ForeignFixture(
                ForeignRepository(
                    "MyRepository",
                    $$"""public async Task Load(IDbConnection conn, int n) { {{body}} }"""
                )
            )
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("""conn.QueryAsync("x");""")]
    [Arguments("""DbConnection!.QueryAsync("x");""")]
    [Arguments("""this.DbConnection!.QueryAsync("x");""")]
    [Arguments("""var c = GetConnection(); c.QueryAsync("x");""")]
    [Arguments("""var c = GetConnection(customFactory: null); c.QueryAsync("x");""")]
    [Arguments("""var c = await GetConnectionAsync(default(CancellationToken)); await c.QueryAsync("x");""")]
    [Arguments("""var c = conn; c = GetConnection(); c.QueryAsync("x");""")]
    [Arguments("""DbStubs.QueryAsync(conn, "x");""")]
    public async Task Eligible_Connection_Should_Offer_A_Fix(string body)
    {
        var keys = await GetOfferedKeysAsync(
            "using System.Threading;\n"
                + ForeignFixture(
                    ForeignRepository(
                        "MyRepository",
                        $$"""public async Task Load(IDbConnection conn) { {{body}} }"""
                    )
                )
        );

        await Assert.That(keys).IsEquivalentTo(["LARC045.PassTransactionEverywhere"]);
    }

    [Test]
    public async Task Inner_Call_That_Cannot_Change_Does_Not_Block_The_Outer_Call()
    {
        const string source = """
            public Task Load(IDbConnection conn) => conn.QueryAsync(_shared.QueryAsync("SELECT 1").Status.ToString());
            """;

        await VerifyFixAsync(
            ForeignFixture(ForeignRepository("[|MyRepository|]", source)),
            ForeignFixture(
                ForeignRepository(
                    "MyRepository",
                    source.Replace(".ToString());", ".ToString(), transaction: Transaction);")
                )
            )
        );
    }

    [Test]
    public async Task Fix_Changes_Only_The_Calls_That_Pass_Verification()
    {
        // The inner call would bind another overload. The outer one is only safe while the inner
        // one changes, so it fails verification in the second round.
        const string stubs = """
            public static class DbStubs
            {
                public static Task<int> QueryAsync(this IDbConnection c, int id, IDbTransaction? tx = null) => Task.FromResult(id);
                public static Task<string> QueryAsync(this IDbConnection c, int id, DbTransaction? tx) => Task.FromResult("");
                public static Task ExecuteAsync(this IDbConnection c, object value, IDbTransaction? tx = null) => Task.CompletedTask;
                public static Task ExecuteAsync(this IDbConnection c, Task<int> value, DbTransaction? tx) => Task.CompletedTask;
                public static Task ExecuteAsync(this IDbConnection c, string sql, IDbTransaction? tx = null) => Task.CompletedTask;
            }
            """;
        const string members = """
            public Task Delete(IDbConnection conn) => conn.ExecuteAsync("DELETE 1");

                public Task Other(IDbConnection conn) => conn.ExecuteAsync(conn.QueryAsync(1));
            """;

        static string Code(string name, string body) =>
            $$"""
                {{FixUsings}}

                {{stubs}}

                {{Repository(name, body)}}
                """;

        await VerifyFixAsync(
            Code("[|MyRepository|]", members),
            Code(
                "MyRepository",
                members.Replace("\"DELETE 1\"", "\"DELETE 1\", tx: Transaction")
            )
        );
    }
}
