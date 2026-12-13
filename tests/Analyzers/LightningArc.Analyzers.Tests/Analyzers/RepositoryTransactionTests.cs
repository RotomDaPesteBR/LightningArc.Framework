using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class RepositoryTransactionTests
{
    private const string Usings = """
        using System.Data;
        using System.Data.Common;
        using System.Threading.Tasks;
        using LightningArc.Data.ADO.Repositories;
        using Dapper;
        """;

    [Test]
    public async Task Dapper_Call_Without_Transaction_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.[|QueryAsync<int>|]("SELECT 1");
                }
            }
            """;

        await AnalyzerVerifier<RepositoryTransactionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Dapper_Call_With_Transaction_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.QueryAsync<int>("SELECT 1", transaction: Transaction);
                }
            }
            """;

        await AnalyzerVerifier<RepositoryTransactionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    // The shared CodeFixVerifier harness does not reference Dapper, so these
    // fix tests declare a minimal local stand-in for the Dapper call shape: a
    // method named QueryAsync with a "transaction" parameter. The analyzer keys
    // off the method name + transaction parameter, not the Dapper type.
    internal const string FixUsings = """
        #nullable enable
        using System.Collections.Generic;
        using System.Data;
        using System.Data.Common;
        using System.Threading.Tasks;
        using LightningArc.Data.ADO.Repositories;
        """;

    internal const string Stub = """
        public static class DbStubs
        {
            public static Task<IEnumerable<int>> QueryAsync(this IDbConnection connection, string sql, IDbTransaction? transaction = null)
            {
                return Task.FromResult<IEnumerable<int>>(new List<int>());
            }
        }
        """;

    [Test]
    public async Task Missing_Transaction_CodeFix_Should_Add_Transaction_Argument()
    {
        const string code = $$"""
            {{FixUsings}}

            {{Stub}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.[|QueryAsync|]("SELECT 1");
                }
            }
            """;

        const string fixedCode = $$"""
            {{FixUsings}}

            {{Stub}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.QueryAsync("SELECT 1", transaction: Transaction);
                }
            }
            """;

        await CodeFixVerifier<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Missing_Transaction_Generic_Call_CodeFix_Should_Append_Transaction_Argument()
    {
        const string genericStub = """
            public static class DbGenericStubs
            {
                public static Task<IEnumerable<int>> QueryAsync<T>(this IDbConnection connection, string sql, IDbTransaction? transaction = null)
                {
                    return Task.FromResult<IEnumerable<int>>(new List<int>());
                }
            }
            """;

        const string code = $$"""
            {{FixUsings}}

            {{genericStub}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.[|QueryAsync<int>|]("SELECT 1");
                }
            }
            """;

        const string fixedCode = $$"""
            {{FixUsings}}

            {{genericStub}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.QueryAsync<int>("SELECT 1", transaction: Transaction);
                }
            }
            """;

        await CodeFixVerifier<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    [Test]
    public async Task Missing_Transaction_FixAll_Should_Fix_Both_Occurrences()
    {
        const string code = $$"""
            {{FixUsings}}

            {{Stub}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.[|QueryAsync|]("SELECT 1");
                    await conn.[|QueryAsync|]("SELECT 2");
                }
            }
            """;

        const string fixedCode = $$"""
            {{FixUsings}}

            {{Stub}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.QueryAsync("SELECT 1", transaction: Transaction);
                    await conn.QueryAsync("SELECT 2", transaction: Transaction);
                }
            }
            """;

        await CodeFixVerifier<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >.VerifyCodeFixAsync(code, fixedCode);
    }

    // Wraps a stub declaration and a repository method body into a fixture.
    private static string Repository(string stubMethod, string members) =>
        $$"""
            {{FixUsings}}

            public static class DbStubs
            {
                {{stubMethod}} => Task.CompletedTask;
            }

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                {{members}}
            }
            """;

    private const string TypeMatchedStub =
        "public static Task QueryAsync(this IDbConnection c, string sql, IDbTransaction? tx = null, int timeout = 0)";

    [Test]
    public async Task Fix_Uses_Actual_Parameter_Name()
    {
        await CodeFixVerifier<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >.VerifyCodeFixAsync(
            Repository(
                TypeMatchedStub,
                """public async Task DoWork(IDbConnection conn) { await conn.[|QueryAsync|]("SELECT 1"); }"""
            ),
            Repository(
                TypeMatchedStub,
                """public async Task DoWork(IDbConnection conn) { await conn.QueryAsync("SELECT 1", tx: Transaction); }"""
            )
        );
    }

    [Test]
    [Arguments("""conn.QueryAsync("SELECT 1", Transaction)""")]
    [Arguments("""conn.QueryAsync(sql: "SELECT 1", Transaction)""")]
    [Arguments("""conn.QueryAsync("SELECT 1", tx: Transaction)""")]
    public async Task Type_Matched_Transaction_Provided_Should_Not_Report_Diagnostic(string call)
    {
        await AnalyzerVerifier<RepositoryTransactionAnalyzer>.VerifyAnalyzerAsync(
            Repository(
                TypeMatchedStub,
                $$"""public async Task DoWork(IDbConnection conn) { await {{call}}; }"""
            )
        );
    }

    [Test]
    public async Task Other_Named_Argument_At_Transaction_Position_Should_Report_Diagnostic()
    {
        await AnalyzerVerifier<RepositoryTransactionAnalyzer>.VerifyAnalyzerAsync(
            Repository(
                TypeMatchedStub,
                """public async Task DoWork(IDbConnection conn) { await conn.[|QueryAsync|]("SELECT 1", timeout: 5); }"""
            )
        );
    }

    [Test]
    // The parameter type does not accept a DbTransaction.
    [Arguments(
        "public static Task QueryAsync(this IDbConnection c, string sql, string? transaction = null)",
        """public async Task DoWork(IDbConnection conn) { await conn.[|QueryAsync|]("SELECT 1"); }"""
    )]
    // Instance property is unreachable from a static method.
    [Arguments(
        TypeMatchedStub,
        """public static async Task DoWork(IDbConnection conn) { await conn.[|QueryAsync|]("SELECT 1"); }"""
    )]
    // A local shadows the inherited property.
    [Arguments(
        TypeMatchedStub,
        """public async Task DoWork(IDbConnection conn) { DbTransaction? Transaction = null; await conn.[|QueryAsync|]("SELECT 1"); _ = Transaction; }"""
    )]
    // Adding the argument would bind a different overload.
    [Arguments(
        "public static Task QueryAsync(this IDbConnection c, string sql, IDbTransaction? tx = null) => Task.CompletedTask; public static Task QueryAsync(this IDbConnection c, string sql, DbTransaction? tx)",
        """public async Task DoWork(IDbConnection conn) { await conn.[|QueryAsync|]("SELECT 1"); }"""
    )]
    public async Task Unsafe_Fix_Should_Not_Be_Offered(string stubMethod, string members)
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >(Repository(stubMethod, members));

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments("var conn = other?.GetConnection(); await conn!.[|QueryAsync|](\"SELECT 1\");")]
    [Arguments("await (other?.GetConnection() ?? own).[|QueryAsync|](\"SELECT 1\");")]
    public async Task Call_On_A_Null_Conditional_Factory_Connection_Should_Not_Offer_A_Fix(
        string body
    )
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >(
            Repository(
                TypeMatchedStub,
                $$"""public async Task DoWork(LightningArc.Data.ADO.Factories.IConnectionFactory? other, IDbConnection own) { {{body}} }"""
            )
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    public async Task Call_On_A_Custom_Factory_Connection_Should_Not_Offer_A_Fix()
    {
        var keys = await CodeFixProbe.GetOfferedKeysAsync<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >(
            Repository(
                TypeMatchedStub,
                """public async Task DoWork(LightningArc.Data.ADO.Factories.IConnectionFactory other) { var conn = GetConnection(other); await conn.[|QueryAsync|]("SELECT 1"); }"""
            )
        );

        await Assert.That(keys).IsEmpty();
    }

    [Test]
    [Arguments(FixAllScope.ContainingMember, "First", 2)]
    [Arguments(FixAllScope.ContainingType, "First,Second", 3)]
    [Arguments(FixAllScope.Document, "First,Second,Third", 4)]
    public async Task FixAll_Stays_In_The_Scope_With_Nested_Calls(
        FixAllScope scope,
        string changed,
        int arguments
    )
    {
        string source = Repository(
            TypeMatchedStub,
            """
            public async Task First(IDbConnection conn) { await conn.[|QueryAsync|](conn.[|QueryAsync|]("SELECT 1").ToString()!); }

                public async Task Second(IDbConnection conn) { await conn.[|QueryAsync|]("SELECT 2"); }
            }

            public class Other : RepositoryBase
            {
                public Other(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task Third(IDbConnection conn) { await conn.[|QueryAsync|]("SELECT 3"); }
            """
        );

        string fixedCode = (
            await CodeFixProbe.ApplyFixAllAsync<
                RepositoryTransactionAnalyzer,
                RepositoryTransactionCodeFixProvider
            >(source, nameof(RepositoryTransactionCodeFixProvider), scope)
        )!;

        await Assert.That(CodeFixProbe.ChangedMethods(source, fixedCode)).IsEqualTo(changed);
        await Assert.That(fixedCode.Split("tx: Transaction").Length - 1).IsEqualTo(arguments);
    }

    [Test]
    public async Task Multiline_Call_Diagnostic_Marks_Only_The_Method_Name()
    {
        const string code = $$""""
            {{Usings}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task DoWork(IDbConnection conn)
                {
                    await conn.[|QueryAsync|](
                        """
                        SELECT Id
                        FROM Users
                        """
                    );
                }
            }
            """";

        await AnalyzerVerifier<RepositoryTransactionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task FixAll_Skips_Only_The_Calls_That_Cannot_Take_The_Transaction()
    {
        // The inner call would bind another overload, so it is dropped. The outer call is only
        // safe while the inner one changes, so it drops out in the next round.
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
        const string source = $$"""
            {{FixUsings}}

            {{stubs}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository(DbConnection conn, DbTransaction trans) : base(conn, trans) {}

                public async Task First(IDbConnection conn) { await conn.[|ExecuteAsync|]("DELETE 1"); }

                public async Task Second(IDbConnection conn) { await conn.[|ExecuteAsync|]("DELETE 2"); }

                public async Task Third(IDbConnection conn) { await conn.[|ExecuteAsync|](conn.[|QueryAsync|](1)); }
            }
            """;

        string fixedCode = (
            await CodeFixProbe.ApplyFixAllAsync<
                RepositoryTransactionAnalyzer,
                RepositoryTransactionCodeFixProvider
            >(source, nameof(RepositoryTransactionCodeFixProvider), FixAllScope.Document)
        )!;

        await Assert
            .That(CodeFixProbe.ChangedMethods(source, fixedCode))
            .IsEqualTo("First,Second");
        await Assert.That(fixedCode.Split("tx: Transaction").Length - 1).IsEqualTo(2);
    }

    [Test]
    public async Task Null_Conditional_Call_Marks_The_Name_And_Gets_The_Transaction()
    {
        const string members = """public Task? DoWork(IDbConnection? conn) => conn?.[|QueryAsync|]("SELECT 1");""";
        const string fixedMembers =
            """public Task? DoWork(IDbConnection? conn) => conn?.QueryAsync("SELECT 1", tx: Transaction);""";

        await CodeFixVerifier<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >.VerifyCodeFixAsync(
            Repository(TypeMatchedStub, members),
            Repository(TypeMatchedStub, fixedMembers)
        );
    }

    [Test]
    [Arguments(100_000)]
    // The span of the call, but in another tree.
    [Arguments(null)]
    public async Task Fix_Is_Not_Offered_For_A_Location_Outside_The_Document(int? start)
    {
        var actions = await CodeFixProbe.GetOfferedActionsAsync<
            RepositoryTransactionAnalyzer,
            RepositoryTransactionCodeFixProvider
        >(
            Repository(
                TypeMatchedStub,
                """public async Task DoWork(IDbConnection conn) { await conn.[|QueryAsync|]("SELECT 1"); }"""
            ),
            rewrite: diagnostic =>
            {
                SyntaxTree tree = diagnostic.Location.SourceTree!;
                Location additional =
                    start == null
                        ? Location.Create(
                            CSharpSyntaxTree.ParseText(tree.ToString()),
                            diagnostic.AdditionalLocations[0].SourceSpan
                        )
                        : Location.Create(tree, new TextSpan(start.Value, 1));

                return Diagnostic.Create(
                    diagnostic.Descriptor,
                    diagnostic.Location,
                    additionalLocations: [additional],
                    "QueryAsync"
                );
            }
        );

        await Assert.That(actions).IsEmpty();
    }
}
