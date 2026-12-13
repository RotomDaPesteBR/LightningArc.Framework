using LightningArc.Analyzers;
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
}
