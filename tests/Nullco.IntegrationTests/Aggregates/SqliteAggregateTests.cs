using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>Sqlite 向けの repository。 dialect はコンパイル時に決まるため、 DB ごとに宣言する。</summary>
[NullcoDialect("Sqlite")]
public partial class SqliteOrderRepository(DbConnection connection, AggregateContext context) : IOrderRepository
{
    private readonly DbConnection _connection = connection;
    private readonly AggregateContext _context = context;

    [NullcoQuery("SELECT * FROM purchase_orders WHERE customer = @customer")]
    public partial Task<List<PurchaseOrder>> FindRawAsync(string customer, CancellationToken cancellationToken = default);

    [NullcoQuery("SELECT * FROM purchase_orders WHERE id = @id")]
    public partial PurchaseOrder? FindRaw(long id);

    [NullcoQuery("SELECT id, customer, created_by FROM purchase_orders WHERE id = @id")]
    public partial IOrderHeadline? FindHeadline(long id);

    [NullcoQuery("UPDATE purchase_orders SET customer = @customer WHERE id = @id")]
    public partial Task<bool> RenameAsync(long id, string customer);

    public PurchaseOrder? FindLocked(long id) => Aggregates.FindById(id, LockMode.PessimisticWrite);
}

[NullcoDialect("Sqlite")]
public partial class SqliteMemberRepository(DbConnection connection) : IMemberRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("Sqlite")]
public partial class SqliteStockRepository(DbConnection connection) : IStockRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("Sqlite")]
public partial class SqliteDocumentRepository(DbConnection connection) : IDocumentRepository
{
    private readonly DbConnection _connection = connection;
}

public sealed class SqliteAggregateDatabase(string connectionString = "Data Source=:memory:;Foreign Keys=True") : AggregateDatabase
{
    public override DbConnection CreateConnection() => new SqliteConnection(connectionString);

    public override string? SkipReason => null;

    public override IOrderRepository Orders => new SqliteOrderRepository(Connection, Context);

    public override IMemberRepository Members => new SqliteMemberRepository(Connection);

    public override IStockRepository Stocks => new SqliteStockRepository(Connection);

    public override IDocumentRepository Documents => new SqliteDocumentRepository(Connection);

    public override string Schema => """
        CREATE TABLE members (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, email TEXT NULL, age INTEGER NOT NULL, is_active BOOLEAN NOT NULL);
        CREATE TABLE purchase_orders (
            id INTEGER PRIMARY KEY AUTOINCREMENT, customer TEXT NOT NULL, status INTEGER NOT NULL, total DECIMAL(10, 2) NOT NULL,
            due_on DATE NULL, tracking_code TEXT NOT NULL, attachment BLOB NULL,
            ship_street TEXT NOT NULL, ship_city TEXT NOT NULL, bill_street TEXT NULL, bill_city TEXT NULL,
            approved_by INTEGER NULL REFERENCES members (id), version INTEGER NOT NULL,
            created_at TEXT NOT NULL, updated_at TEXT NOT NULL, created_by TEXT NULL, updated_by TEXT NULL,
            channel TEXT NOT NULL, region VARCHAR(200) DEFAULT 'jp');
        CREATE TABLE order_lines (
            purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), purchase_orders_key INTEGER NOT NULL,
            sku TEXT NOT NULL, quantity INTEGER NOT NULL, PRIMARY KEY (purchase_orders, purchase_orders_key));
        CREATE TABLE line_discounts (
            purchase_orders BIGINT NOT NULL, purchase_orders_key INTEGER NOT NULL, order_lines_key INTEGER NOT NULL,
            code TEXT NOT NULL, amount DECIMAL(10, 2) NOT NULL,
            FOREIGN KEY (purchase_orders, purchase_orders_key) REFERENCES order_lines (purchase_orders, purchase_orders_key));
        CREATE TABLE order_tags (purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), label TEXT NOT NULL);
        CREATE TABLE order_notes (order_id BIGINT NOT NULL REFERENCES purchase_orders (id), lang VARCHAR(10) NOT NULL, body TEXT NOT NULL);
        CREATE TABLE receipts (id INTEGER PRIMARY KEY AUTOINCREMENT, purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), number TEXT NOT NULL);
        CREATE TABLE receipt_items (receipts INTEGER NOT NULL REFERENCES receipts (id), receipts_key INTEGER NOT NULL, label TEXT NOT NULL);
        CREATE TABLE stocks (warehouse VARCHAR(20) NOT NULL, sku VARCHAR(20) NOT NULL, quantity INTEGER NOT NULL, version BIGINT NOT NULL, PRIMARY KEY (warehouse, sku));
        CREATE TABLE stock_moves (
            stocks_warehouse VARCHAR(20) NOT NULL, stocks_sku VARCHAR(20) NOT NULL, stocks_key INTEGER NOT NULL, delta INTEGER NOT NULL,
            FOREIGN KEY (stocks_warehouse, stocks_sku) REFERENCES stocks (warehouse, sku));
        CREATE TABLE documents (id TEXT PRIMARY KEY, title TEXT NOT NULL)
        """;
}

public sealed class SqliteAggregateTests : AggregateTests
{
    protected override AggregateDatabase CreateDatabase() => new SqliteAggregateDatabase();

    [Fact]
    public async Task Connection_factory_opens_and_disposes_per_operation()
    {
        var path = System.IO.Path.GetTempFileName();
        var opened = new List<SqliteConnection>();
        try
        {
            var repository = new FactoryStockRepository(() =>
            {
                var connection = new SqliteConnection("Data Source=" + path + ";Pooling=False");
                opened.Add(connection);
                return connection;
            });
            await using (var setup = new SqliteConnection("Data Source=" + path + ";Pooling=False"))
            {
                await setup.OpenAsync();
                await using var command = setup.CreateCommand();
                command.CommandText = """
                    CREATE TABLE stocks (warehouse TEXT, sku TEXT, quantity INTEGER, version INTEGER, PRIMARY KEY (warehouse, sku));
                    CREATE TABLE stock_moves (stocks_warehouse TEXT, stocks_sku TEXT, stocks_key INTEGER, delta INTEGER);
                    """;
                await command.ExecuteNonQueryAsync();
            }
            var key = new StockKey("east", "A");
            await repository.SaveAsync(new Stock(key, 1, 0, new[] { new StockMove(4) }));
            Assert.Equal(4, Assert.Single((await repository.FindByIdAsync(key))!.Moves).Delta);
            await foreach (var stock in repository.StreamAll()) Assert.Equal(key, stock.Key);

            Assert.Equal(3, opened.Count);
            Assert.All(opened, c => Assert.Equal(System.Data.ConnectionState.Closed, c.State));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}

[NullcoDialect("Sqlite")]
public partial class FactoryStockRepository(Func<DbConnection> open) : IAsyncCrudRepository<Stock, StockKey>
{
    private readonly Func<DbConnection> _open = open;

    public partial IAsyncEnumerable<Stock> StreamAll();
}
