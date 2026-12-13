using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using LightningArc.Data.Abstractions.UnitOfWork;
using LightningArc.Data.ADO.Factories;
using LightningArc.Data.ADO.Repositories;
using LightningArc.Data.ADO.Tests.Mocks;
using LightningArc.Data.ADO.UnitOfWork;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sut = LightningArc.Data.ADO.UnitOfWork.UnitOfWork;

namespace LightningArc.Data.Tests.UnitOfWork;

public class UnitOfWorkLoggingTests
{
    private sealed class Faults
    {
        public bool Commit { get; set; }
        public bool Rollback { get; set; }
        public bool TransactionDispose { get; set; }
        public bool Close { get; set; }
        public bool ConnectionDispose { get; set; }
        public int Released { get; set; }
    }

    private sealed class FaultyConnection(Faults faults) : DbConnection
    {
        [AllowNull]
        public override string ConnectionString { get; set; } = "";
        public override string Database => "";
        public override string DataSource => "";
        public override string ServerVersion => "";
        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName) { }

        public override void Open() { }

        public override void Close()
        {
            if (faults.Close)
                throw new InvalidOperationException("close");
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
            new FaultyTransaction(this, faults);

        protected override DbCommand CreateDbCommand() => null!;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                faults.Released++;
            if (disposing && faults.ConnectionDispose)
                throw new InvalidOperationException("dispose connection");
        }
    }

    private sealed class FaultyTransaction(DbConnection connection, Faults faults) : DbTransaction
    {
        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        public override void Commit()
        {
            if (faults.Commit)
                throw new InvalidOperationException("commit");
        }

        public override void Rollback()
        {
            if (faults.Rollback)
                throw new InvalidOperationException("rollback");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && faults.TransactionDispose)
                throw new InvalidOperationException("dispose transaction");
        }
    }

    private sealed class Factory(Faults faults) : IConnectionFactory
    {
        public DbConnection GetConnection() => new FaultyConnection(faults);
    }

    private static (Sut Uow, CapturingLogger<Sut> Logger) Create(Faults? faults = null)
    {
        CapturingLogger<Sut> logger = new();
        return (new Sut(new Factory(faults ?? new Faults()), logger), logger);
    }

    private static async Task Begin(Sut uow, bool useAsync)
    {
        if (useAsync)
            await uow.BeginAsync();
        else
            uow.Begin();
    }

    private static async Task Commit(Sut uow, bool useAsync)
    {
        if (useAsync)
            await uow.CommitAsync();
        else
            uow.Commit();
    }

    private static async Task Rollback(Sut uow, bool useAsync)
    {
        if (useAsync)
            await uow.RollbackAsync();
        else
            uow.Rollback();
    }

    private sealed class ThrowingLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => throw new InvalidOperationException("logger");
    }

    private sealed class Repository(IConnectionFactory factory, ILogger logger)
        : RepositoryBase(factory, null, logger)
    {
        public void Use() => ReleaseConnection(ConnectionFactory!.GetConnection());
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ThrowingLogger_ShouldNotChangeOutcomeOrLeak(bool useAsync)
    {
        Faults faults = new();
        Sut uow = new(new Factory(faults), new ThrowingLogger<Sut>());

        await Begin(uow, useAsync);
        await Commit(uow, useAsync);
        await Assert.That(uow.State).IsEqualTo(UnitOfWorkState.Committed);

        faults.Rollback = true;
        faults.TransactionDispose = true;
        await Begin(uow, useAsync);
        await Rollback(uow, useAsync);
        await Assert.That(uow.State).IsEqualTo(UnitOfWorkState.Failed);

        await Begin(uow, useAsync);
        if (useAsync)
            await uow.DisposeAsync();
        else
            uow.Dispose();

        await Assert.That(uow.State).IsEqualTo(UnitOfWorkState.Disposed);
        await Assert.That(faults.Released).IsEqualTo(3);
    }

    [Test]
    public async Task ThrowingLogger_ShouldNotFailRepositoryRelease()
    {
        Faults faults = new();
        Repository repo = new(new Factory(faults), new ThrowingLogger<Repository>());

        repo.Use();

        await Assert.That(faults.Released).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task BeginCommit_ShouldLogBegunThenCommitted(bool useAsync)
    {
        var (uow, logger) = Create();

        await Begin(uow, useAsync);
        await Commit(uow, useAsync);

        await Assert
            .That(logger.EventNames)
            .IsEquivalentTo(["TransactionBegun", "TransactionCommitted"]);
        await Assert.That(logger.Entries.All(e => e.Level == LogLevel.Debug)).IsTrue();
        await Assert
            .That(logger.Entries[0].Values["DbConnectionId"])
            .IsEqualTo(logger.Entries[1].Values["DbConnectionId"]);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task BeginRollback_ShouldLogBegunThenRolledBack(bool useAsync)
    {
        var (uow, logger) = Create();

        await Begin(uow, useAsync);
        await Rollback(uow, useAsync);

        await Assert
            .That(logger.EventNames)
            .IsEquivalentTo(["TransactionBegun", "TransactionRolledBack"]);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Rollback_ShouldLogWarning_WhenRollbackThrows(bool useAsync)
    {
        var (uow, logger) = Create(new Faults { Rollback = true });

        await Begin(uow, useAsync);
        await Rollback(uow, useAsync);

        await Assert
            .That(logger.EventNames)
            .IsEquivalentTo(["TransactionBegun", "RollbackFailed"]);
        await Assert.That(logger.Entries[1].Level).IsEqualTo(LogLevel.Warning);
        await Assert.That(logger.Entries[1].Exception!.Message).IsEqualTo("rollback");
        await Assert.That(uow.State).IsEqualTo(UnitOfWorkState.Failed);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Dispose_ShouldLogWarning_WhenStillActive(bool useAsync)
    {
        var (uow, logger) = Create();
        await Begin(uow, useAsync);

        if (useAsync)
            await uow.DisposeAsync();
        else
            uow.Dispose();

        await Assert
            .That(logger.EventNames)
            .IsEquivalentTo(["TransactionBegun", "DisposedWhileActive"]);
        await Assert.That(logger.Entries[1].Level).IsEqualTo(LogLevel.Warning);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Release_ShouldLogWarning_PerFailingOperation(bool useAsync)
    {
        var (uow, logger) = Create(
            new Faults
            {
                TransactionDispose = true,
                Close = true,
                ConnectionDispose = true,
            }
        );

        await Begin(uow, useAsync);
        await Commit(uow, useAsync);

        List<LogEntry> failures = logger
            .Entries.Where(e => e.EventId.Name == "ReleaseFailed")
            .ToList();
        await Assert
            .That(failures.Select(e => (string)e.Values["Operation"]!))
            .IsEquivalentTo(["dispose transaction", "close connection", "dispose connection"]);
        await Assert
            .That(failures.All(e => e.Level == LogLevel.Warning && e.Exception is not null))
            .IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Commit_ShouldNotLogWarningOrCommitted_WhenCommitThrows(bool useAsync)
    {
        var (uow, logger) = Create(new Faults { Commit = true });
        await Begin(uow, useAsync);

        await Assert.That(() => Commit(uow, useAsync)).Throws<InvalidOperationException>();

        await Assert.That(logger.EventNames).IsEquivalentTo(["TransactionBegun"]);
    }

    [Test]
    public async Task Rollback_ShouldLogNothingMore_AfterCommit()
    {
        var (uow, logger) = Create();
        uow.Begin();
        uow.Commit();

        uow.Rollback();
        uow.Dispose();

        await Assert
            .That(logger.EventNames)
            .IsEquivalentTo(["TransactionBegun", "TransactionCommitted"]);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AddDbUnitOfWork_ShouldResolve_WithAndWithoutLogger(bool withLogger)
    {
        CapturingLogger<Sut> logger = new();
        ServiceCollection services = new();
        services.AddSingleton<IConnectionFactory>(new Factory(new Faults()));
        services.AddDbUnitOfWork();
        if (withLogger)
            services.AddSingleton<ILogger<Sut>>(logger);

        using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();
        IDbUnitOfWork uow = scope.ServiceProvider.GetRequiredService<IDbUnitOfWork>();
        uow.Begin();

        await Assert.That(logger.Entries.Count).IsEqualTo(withLogger ? 1 : 0);
    }
}
