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
}
