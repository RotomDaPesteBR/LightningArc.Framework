using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using LightningArc.Data.Abstractions.Mappers;
using LightningArc.Data.ADO.Factories;
using LightningArc.Data.ADO.Repositories;
using LightningArc.Data.ADO.Tests.Mocks;
using Microsoft.Extensions.Logging;

namespace LightningArc.Data.Tests.Repositories;

public class RepositoryBaseTests
{
    private class TestDbTransaction(TestDbConnection connection) : DbTransaction
    {
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }

        protected override DbConnection DbConnection { get; } = connection;
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        public override void Commit() => CommitCount++;
        public override void Rollback() => RollbackCount++;
    }

    private class TestDbConnection : DbConnection
    {
        public int CloseCount { get; private set; }
        public int DisposeCount { get; private set; }

        [AllowNull]
        public override string ConnectionString { get; set; } = "";
        public override string Database => "";
        public override string DataSource => "";
        public override string ServerVersion => "";
        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName) { }

        public override void Close() => CloseCount++;

        public override void Open() { }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => null!;

        protected override DbCommand CreateDbCommand() => null!;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                DisposeCount++;
            base.Dispose(disposing);
        }
    }

    private class ConnectionFactoryStub(DbConnection connection) : IConnectionFactory
    {
        public DbConnection GetConnection() => connection;
    }

    private class InternalTestRepository : RepositoryBase
    {
        public InternalTestRepository(IConnectionFactory factory)
            : base(factory) { }

        public InternalTestRepository(IConnectionFactory factory, IMapper? mapper, ILogger? logger)
            : base(factory, mapper, logger) { }

        public InternalTestRepository(DbConnection conn, DbTransaction trans)
            : base(conn, trans) { }

        public InternalTestRepository(
            DbConnection conn,
            DbTransaction trans,
            IMapper? mapper,
            ILogger? logger
        )
            : base(conn, trans, mapper, logger) { }

        public Task<DbConnection> GetConnectionAsync() => base.GetConnectionAsync();

        public new DbConnection GetConnection() => base.GetConnection();

        public DbConnection GetConnectionFrom(IConnectionFactory factory) =>
            base.GetConnection(factory);

        public new void ReleaseConnection(DbConnection conn) => base.ReleaseConnection(conn);

        public new ILogger Logger => base.Logger;
        public new IMapper Mapper => base.Mapper;
    }

    [Test]
    public async Task Logger_ShouldNotBeNull_EvenWhenNullProvided()
    {
        // Arrange
        TestDbConnection mockConn = new();
        ConnectionFactoryStub factory = new(mockConn);
        InternalTestRepository repo = new(factory, null, null);

        // Act
        ILogger logger = repo.Logger;

        // Assert
        await Assert.That(logger).IsNotNull();
    }

    [Test]
    public async Task Mapper_ShouldThrow_WhenNotProvided()
    {
        // Arrange
        TestDbConnection mockConn = new();
        ConnectionFactoryStub factory = new(mockConn);
        InternalTestRepository repo = new(factory);

        // Act & Assert
        await Assert.That(() => repo.Mapper).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Mapper_ShouldReturnProvidedInstance()
    {
        // Arrange
        TestDbConnection mockConn = new();
        ConnectionFactoryStub factory = new(mockConn);
        MockMapper mockMapper = new();
        InternalTestRepository repo = new(factory, mockMapper, null);

        // Act
        IMapper mapper = repo.Mapper;

        // Assert
        await Assert.That(mapper).IsEqualTo(mockMapper);
    }

    [Test]
    public async Task GetConnection_ShouldReturnFactoryConnection_WhenNoConnectionProvided()
    {
        // Arrange
        TestDbConnection mockConn = new();
        ConnectionFactoryStub factory = new(mockConn);
        InternalTestRepository repo = new(factory);

        // Act
        DbConnection conn = repo.GetConnection();

        // Assert
        await Assert.That(conn).IsEqualTo(mockConn);
    }

    [Test]
    public async Task GetConnection_ShouldReturnProvidedConnection_WhenConnectionProvidedInConstructor()
    {
        // Arrange
        TestDbConnection mockConn = new();
        InternalTestRepository repo = new(mockConn, null!);

        // Act
        DbConnection conn = repo.GetConnection();

        // Assert
        await Assert.That(conn).IsEqualTo(mockConn);
    }

    [Test]
    public async Task ReleaseConnection_ShouldNotClose_WhenConnectionWasProvidedInConstructor()
    {
        // Arrange
        TestDbConnection mockConn = new();
        InternalTestRepository repo = new(mockConn, null!);

        // Act
        repo.ReleaseConnection(mockConn);

        // Assert
        await Assert.That(mockConn.CloseCount).IsEqualTo(0);
    }

    [Test]
    public async Task ReleaseConnection_ShouldCloseAndDispose_WhenConnectionWasCreatedLocally()
    {
        // Arrange
        TestDbConnection mockConn = new();
        ConnectionFactoryStub factory = new(mockConn);
        InternalTestRepository repo = new(factory);

        // Act
        repo.ReleaseConnection(mockConn);

        // Assert
        await Assert.That(mockConn.CloseCount).IsEqualTo(1);
        await Assert.That(mockConn.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Repository_WithProvidedConnection_ShouldNotDisposeOnRelease()
    {
        // Arrange - connection provided via UoW pattern
        TestDbConnection mockConn = new();
        TestDbTransaction mockTrans = new(mockConn);

        // Act - release without factory should not dispose provided connection
        InternalTestRepository repo = new(mockConn, mockTrans);
        repo.ReleaseConnection(mockConn);

        // Assert - connection remains managed by UoW
        await Assert.That(mockConn.DisposeCount).IsEqualTo(0);
        await Assert.That(mockConn.CloseCount).IsEqualTo(0);
    }
    [Test]
    public async Task ReleaseConnection_ShouldCloseCustomFactoryConnection_WhenRepositoryIsTransactional()
    {
        // Arrange
        TestDbConnection owned = new();
        TestDbConnection custom = new();
        InternalTestRepository repo = new(owned, new TestDbTransaction(owned));

        // Act
        repo.ReleaseConnection(repo.GetConnectionFrom(new ConnectionFactoryStub(custom)));

        // Assert
        await Assert.That(custom.CloseCount).IsEqualTo(1);
        await Assert.That(custom.DisposeCount).IsEqualTo(1);
        await Assert.That(owned.CloseCount).IsEqualTo(0);
    }

    [Test]
    public async Task ReleaseConnection_ShouldNotClose_WhenCustomFactoryReturnsBorrowedConnection()
    {
        // Arrange
        TestDbConnection owned = new();
        InternalTestRepository repo = new(owned, new TestDbTransaction(owned));

        // Act
        repo.ReleaseConnection(repo.GetConnectionFrom(new ConnectionFactoryStub(owned)));

        // Assert
        await Assert.That(owned.CloseCount).IsEqualTo(0);
        await Assert.That(owned.DisposeCount).IsEqualTo(0);
    }
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Logging_ShouldRecordOpenAndClose_ForFactoryConnection(bool useAsync)
    {
        // Arrange
        TestDbConnection mockConn = new();
        CapturingLogger<RepositoryBaseTests> logger = new();
        InternalTestRepository repo = new(new ConnectionFactoryStub(mockConn), null, logger);

        // Act
        DbConnection conn = useAsync ? await repo.GetConnectionAsync() : repo.GetConnection();
        repo.ReleaseConnection(conn);

        // Assert
        int id = RuntimeHelpers.GetHashCode(mockConn);
        await Assert
            .That(logger.EventNames)
            .IsEquivalentTo(["ConnectionOpened", "ConnectionClosed"]);
        await Assert.That(logger.Entries.All(e => e.Level == LogLevel.Debug)).IsTrue();
        await Assert
            .That(logger.Entries.All(e => Equals(e.Values["DbConnectionId"], id)))
            .IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Logging_ShouldRecordOnlyHandoff_ForBorrowedConnection(bool useAsync)
    {
        // Arrange
        TestDbConnection mockConn = new();
        CapturingLogger<RepositoryBaseTests> logger = new();
        InternalTestRepository repo = new(mockConn, new TestDbTransaction(mockConn), null, logger);

        // Act
        DbConnection conn = useAsync ? await repo.GetConnectionAsync() : repo.GetConnection();
        repo.ReleaseConnection(conn);

        // Assert
        LogEntry entry = logger.Entries.Single();
        await Assert.That(entry.EventId.Name).IsEqualTo("ConnectionHandoff");
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Trace);
        await Assert
            .That(entry.Values["DbConnectionId"])
            .IsEqualTo(RuntimeHelpers.GetHashCode(mockConn));
    }

    [Test]
    public async Task Logging_ShouldRecordNothing_WhenReleasingNull()
    {
        // Arrange
        CapturingLogger<RepositoryBaseTests> logger = new();
        InternalTestRepository repo = new(
            new ConnectionFactoryStub(new TestDbConnection()),
            null,
            logger
        );

        // Act
        repo.ReleaseConnection(null!);

        // Assert
        await Assert.That(logger.Entries).IsEmpty();
    }
}


