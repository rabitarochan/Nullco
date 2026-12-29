using System;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Threading.Tasks;
using Dapper;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Postgres;
using Nullco.IntegrationTests.SqlServer;
using Nullco.Transactions;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>Nullco の 2 種類の repository と Dapper を、 1 つの transaction で使う service。</summary>
public partial class WarehouseService(DbTransactionManager transactions, IStockRepository stocks, IDocumentRepository documents, string parameterPrefix)
{
    [NullcoTransactional]
    public partial Task ReceiveAsync(string sku, Exception? failure);

    private async Task ReceiveCoreAsync(string sku, Exception? failure)
    {
        // Save は同期、 SaveAsync は非同期。 どちらも子の行を含めて自前の transaction を始めるため、 外側に参加する必要がある
        stocks.Save(new Stock(new StockKey("tokyo", sku), 1, 0, [new StockMove(1)]));
        await documents.SaveAsync(new Document { Id = Guid.NewGuid(), Title = sku, IsNew = true });
        await WriteLogAsync(sku);
        if (failure is not null) throw failure;
    }

    [NullcoTransactional]
    public partial Task ReceiveBothAsync(Exception? failure);

    private async Task ReceiveBothCoreAsync(Exception? failure)
    {
        await ReceiveAsync("a", null);
        await ReceiveAsync("b", failure);
    }

    [NullcoTransactional]
    public partial Task SwallowAsync();

    private async Task SwallowCoreAsync()
    {
        try { await ReceiveAsync("a", new FormatException()); } catch (FormatException) { }
    }

    [NullcoTransactional]
    public partial Task ReceiveWithOptionalAsync();

    private async Task ReceiveWithOptionalCoreAsync()
    {
        await ReceiveAsync("a", null);
        try { await OptionalAsync(new FormatException()); } catch (FormatException) { }
        await OptionalAsync(null);
    }

    [NullcoTransactional(Propagation = Propagation.Nested)]
    public partial Task OptionalAsync(Exception? failure);

    private Task OptionalCoreAsync(Exception? failure) => ReceiveAsync("optional", failure);

    [NullcoTransactional]
    public partial Task ReceiveWithAuditAsync();

    private async Task ReceiveWithAuditCoreAsync()
    {
        await AuditAsync();
        await ReceiveAsync("a", new FormatException());
    }

    [NullcoTransactional(Propagation = Propagation.RequiresNew)]
    public partial Task AuditAsync();

    private Task AuditCoreAsync() => WriteLogAsync("audit");

    [NullcoTransactional(IsolationLevel = IsolationLevel.Serializable, NoRollbackFor = [typeof(TimeoutException)])]
    public partial Task<int> ReceiveLateAsync();

    private async Task<int> ReceiveLateCoreAsync()
    {
        await WriteLogAsync("late");
        throw new TimeoutException();
    }

    // detail を先に渡し、 Oracle でも名前で対応することを確かめる
    public Task WriteLogAsync(string message, DbTransaction? transaction = null) => transactions.Connection.ExecuteAsync(
        $"INSERT INTO tx_log (message, detail) VALUES ({parameterPrefix}message, {parameterPrefix}detail)",
        new { detail = "detail", message },
        transaction);
}

public abstract class TransactionTests : IAsyncLifetime
{
    private AggregateDatabase _db = null!;
    private DbTransactionManager _manager = null!;
    private WarehouseService _service = null!;

    protected abstract AggregateDatabase CreateDatabase();

    protected virtual string ParameterPrefix => "@";

    /// <summary>SQLite は、 書き込む transaction を同時に 1 つしか持てない。</summary>
    protected virtual bool AllowsConcurrentWriters => true;

    public async Task InitializeAsync()
    {
        _db = CreateDatabase();
        await _db.InitializeAsync();
        if (_db.SkipReason is not null) return;
        await using (_db.Connection)
        {
            await _db.Connection.ExecuteAsync("DROP TABLE IF EXISTS tx_log");
            await _db.Connection.ExecuteAsync("CREATE TABLE tx_log (message VARCHAR(100) NOT NULL, detail VARCHAR(100) NOT NULL)");
        }
        _manager = new DbTransactionManager(_db.CreateConnection);
        _db.Connection = _manager.Connection;
        _service = new WarehouseService(_manager, _db.Stocks, _db.Documents, ParameterPrefix);
    }

    public virtual async Task DisposeAsync()
    {
        if (_manager is not null) await _manager.DisposeAsync();
        await _db.DisposeAsync();
    }

    [SkippableFact]
    public async Task Commits_nullco_and_dapper_together()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        await _service.ReceiveBothAsync(null);
        Assert.Equal(ConnectionState.Closed, _manager.Connection.State);
        await AssertRows(received: 2, logs: 2);
        Assert.Equal("detail", await _manager.Connection.QueryFirstAsync<string>("SELECT detail FROM tx_log WHERE message = 'a'"));
    }

    [SkippableFact]
    public async Task Rolls_back_everything()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        await Assert.ThrowsAsync<FormatException>(() => _service.ReceiveBothAsync(new FormatException()));
        await AssertRows(received: 0, logs: 0);
    }

    [SkippableFact]
    public async Task Swallowed_failure_prevents_the_commit()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        await Assert.ThrowsAsync<TransactionRolledBackException>(_service.SwallowAsync);
        await AssertRows(received: 0, logs: 0);
    }

    [SkippableFact]
    public async Task Nested_failure_keeps_the_outer_changes()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        await _service.ReceiveWithOptionalAsync();
        await AssertRows(received: 2, logs: 2);
    }

    [SkippableFact]
    public async Task Requires_new_is_committed_on_its_own()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        Skip.IfNot(AllowsConcurrentWriters, "This database allows only one writing transaction.");
        await Assert.ThrowsAsync<FormatException>(_service.ReceiveWithAuditAsync);
        await AssertRows(received: 0, logs: 1);
    }

    [SkippableFact]
    public async Task Excluded_exception_commits()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        await Assert.ThrowsAsync<TimeoutException>(_service.ReceiveLateAsync);
        await AssertRows(received: 0, logs: 1);
    }

    [SkippableFact]
    public async Task Existing_ways_to_begin_a_transaction_join()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        await using (await _manager.BeginAsync())
        {
            await using (var inner = await NullcoTransaction.BeginAsync(_manager.Connection))
            {
                await _service.ReceiveAsync("a", null);
                inner.Commit();
            }
            await using (var inner = await _manager.Connection.BeginTransactionAsync())
            {
                await _service.WriteLogAsync("b", inner);
                await inner.CommitAsync();
            }
        }
        await AssertRows(received: 0, logs: 0);

        await using (var alone = await NullcoTransaction.BeginAsync(_manager.Connection))
        {
            await _service.ReceiveAsync("a", null);
            alone.Commit();
        }
        await AssertRows(received: 1, logs: 1);
    }

    private async Task AssertRows(int received, int logs)
    {
        Assert.Equal(received, _db.Stocks.Count());
        Assert.Equal(received, await _db.Documents.CountAsync());
        Assert.Equal(logs, await _manager.Connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM tx_log"));
    }
}

public sealed class SqliteTransactionTests : TransactionTests
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db");

    protected override bool AllowsConcurrentWriters => false;

    protected override AggregateDatabase CreateDatabase() => new SqliteAggregateDatabase($"Data Source={_path};Foreign Keys=True;Pooling=False");

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        File.Delete(_path);
    }
}

[Collection("Postgres")]
public sealed class PostgreSqlTransactionTests(PostgresContainerFixture fixture) : TransactionTests
{
    protected override AggregateDatabase CreateDatabase() => new PostgreSqlAggregateDatabase(fixture);
}

[Collection("MySql")]
public sealed class MySqlTransactionTests : TransactionTests
{
    protected override AggregateDatabase CreateDatabase() => new MySqlAggregateDatabase();
}

[Collection("SqlServer")]
public sealed class SqlServerTransactionTests(SqlServerContainerFixture fixture) : TransactionTests
{
    protected override AggregateDatabase CreateDatabase() => new SqlServerAggregateDatabase(fixture);
}
