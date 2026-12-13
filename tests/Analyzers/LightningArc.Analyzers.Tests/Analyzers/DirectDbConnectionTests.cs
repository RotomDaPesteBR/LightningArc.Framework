using LightningArc.Analyzers;
using LightningArc.Analyzers.Tests.Verifiers;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

public class DirectDbConnectionTests
{
    private const string Usings = """
        using System.Data;
        using System.Data.Common;
        using LightningArc.Data.ADO.Repositories;
        """;

    [Test]
    public async Task New_DbConnection_In_Repository_Should_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class FakeConnection : DbConnection 
            {
                protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new System.NotImplementedException();
                public override void ChangeDatabase(string databaseName) => throw new System.NotImplementedException();
                public override void Close() => throw new System.NotImplementedException();
                public override string ConnectionString { get; set; }
                public override string Database => "";
                public override string DataSource => "";
                public override void Open() => throw new System.NotImplementedException();
                public override string ServerVersion => "";
                public override ConnectionState State => ConnectionState.Closed;
                protected override DbCommand CreateDbCommand() => throw new System.NotImplementedException();
            }

            public class MyRepository : RepositoryBase
            {
                public MyRepository() : base((DbConnection)null!, (DbTransaction)null!) {}

                public void DoWork()
                {
                    var conn = [|new FakeConnection()|];
                }
            }
            """;

        await AnalyzerVerifier<DirectDbConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Unrelated_Type_Named_DbConnection_Not_Reported()
    {
        const string code = """
            using LightningArc.Data.ADO.Repositories;

            namespace Other
            {
                public class DbConnection { }
            }

            public class MyRepository : RepositoryBase
            {
                public MyRepository() : base((System.Data.Common.DbConnection)null!, (System.Data.Common.DbTransaction)null!) {}

                public void DoWork()
                {
                    var conn = new Other.DbConnection();
                }
            }
            """;

        await AnalyzerVerifier<DirectDbConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task IDbConnection_Implementation_Reported()
    {
        const string code = $$"""
            {{Usings}}

            public class CustomConnection : IDbConnection
            {
                public string ConnectionString { get; set; } = "";
                public int ConnectionTimeout => 0;
                public string Database => "";
                public ConnectionState State => ConnectionState.Closed;
                public IDbTransaction BeginTransaction() => throw new System.NotImplementedException();
                public IDbTransaction BeginTransaction(IsolationLevel il) => throw new System.NotImplementedException();
                public void ChangeDatabase(string databaseName) { }
                public void Close() { }
                public IDbCommand CreateCommand() => throw new System.NotImplementedException();
                public void Open() { }
                public void Dispose() { }
            }

            public class MyRepository : RepositoryBase
            {
                public MyRepository() : base((DbConnection)null!, (DbTransaction)null!) {}

                public void DoWork()
                {
                    var conn = [|new CustomConnection()|];
                }
            }
            """;

        await AnalyzerVerifier<DirectDbConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task TargetTyped_New_Connection_In_Repository_Reported()
    {
        const string code = $$"""
            {{Usings}}

            public class FakeConnection : DbConnection
            {
                public FakeConnection(string connectionString) => ConnectionString = connectionString;
                protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new System.NotImplementedException();
                public override void ChangeDatabase(string databaseName) => throw new System.NotImplementedException();
                public override void Close() => throw new System.NotImplementedException();
                public override string ConnectionString { get; set; }
                public override string Database => "";
                public override string DataSource => "";
                public override void Open() => throw new System.NotImplementedException();
                public override string ServerVersion => "";
                public override ConnectionState State => ConnectionState.Closed;
                protected override DbCommand CreateDbCommand() => throw new System.NotImplementedException();
            }

            public class MyRepository : RepositoryBase
            {
                private FakeConnection _connection = null!;

                public MyRepository() : base((DbConnection)null!, (DbTransaction)null!) {}

                public void Local()
                {
                    FakeConnection conn = [|new("cs")|];
                }

                public void Field()
                {
                    _connection = [|new("cs")|];
                }

                public FakeConnection Returned()
                {
                    return [|new("cs")|];
                }
            }
            """;

        await AnalyzerVerifier<DirectDbConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task Unrelated_Interface_Named_IDbConnection_Not_Reported()
    {
        const string code = """
            using LightningArc.Data.ADO.Repositories;

            namespace Other
            {
                public interface IDbConnection { }

                public class Client : IDbConnection { }
            }

            public class MyRepository : RepositoryBase
            {
                public MyRepository() : base((System.Data.Common.DbConnection)null!, (System.Data.Common.DbTransaction)null!) {}

                public void DoWork()
                {
                    var client = new Other.Client();
                    Other.Client typed = new();
                }
            }
            """;

        await AnalyzerVerifier<DirectDbConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }

    [Test]
    public async Task GetConnection_In_Repository_Should_Not_Report_Diagnostic()
    {
        const string code = $$"""
            {{Usings}}

            public class MyRepository : RepositoryBase
            {
                public MyRepository() : base((DbConnection)null!, (DbTransaction)null!) {}

                public void DoWork()
                {
                    var conn = GetConnection();
                }
            }
            """;

        await AnalyzerVerifier<DirectDbConnectionAnalyzer>.VerifyAnalyzerAsync(code);
    }
}
