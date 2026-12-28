using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Postgres;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>PostgreSql 向けの repository。 dialect はコンパイル時に決まるため、 DB ごとに宣言する。</summary>
[NullcoDialect("PostgreSql")]
public partial class PostgreSqlOrderRepository(DbConnection connection, AggregateContext context) : IOrderRepository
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

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlMemberRepository(DbConnection connection) : IMemberRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlStockRepository(DbConnection connection) : IStockRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlDocumentRepository(DbConnection connection) : IDocumentRepository
{
    private readonly DbConnection _connection = connection;
}

public sealed class PostgreSqlAggregateDatabase(PostgresContainerFixture fixture) : AggregateDatabase
{
    public override DbConnection CreateConnection() => new NpgsqlConnection(fixture.ConnectionString);

    public override string? SkipReason => fixture.SkipReason;

    public override IOrderRepository Orders => new PostgreSqlOrderRepository(Connection, Context);

    public override IMemberRepository Members => new PostgreSqlMemberRepository(Connection);

    public override IStockRepository Stocks => new PostgreSqlStockRepository(Connection);

    public override IDocumentRepository Documents => new PostgreSqlDocumentRepository(Connection);

    public override string Schema => """
        DROP TABLE IF EXISTS line_discounts;
        DROP TABLE IF EXISTS order_lines;
        DROP TABLE IF EXISTS order_tags;
        DROP TABLE IF EXISTS order_notes;
        DROP TABLE IF EXISTS receipt_items;
        DROP TABLE IF EXISTS receipts;
        DROP TABLE IF EXISTS purchase_orders;
        DROP TABLE IF EXISTS stock_moves;
        DROP TABLE IF EXISTS stocks;
        DROP TABLE IF EXISTS members;
        DROP TABLE IF EXISTS documents;
        CREATE TABLE members (id SERIAL PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL, age INTEGER NOT NULL, is_active BOOLEAN NOT NULL);
        CREATE TABLE purchase_orders (
            id BIGSERIAL PRIMARY KEY, customer TEXT NOT NULL, status INTEGER NOT NULL, total DECIMAL(10, 2) NOT NULL,
            due_on DATE NULL, tracking_code UUID NOT NULL, attachment BYTEA NULL,
            ship_street TEXT NOT NULL, ship_city TEXT NOT NULL, bill_street TEXT NULL, bill_city TEXT NULL,
            approved_by INTEGER NULL REFERENCES members (id), version INTEGER NOT NULL,
            created_at TIMESTAMPTZ NOT NULL, updated_at TIMESTAMPTZ NOT NULL, created_by TEXT NULL, updated_by TEXT NULL,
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
        CREATE TABLE receipts (id SERIAL PRIMARY KEY, purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), number TEXT NOT NULL);
        CREATE TABLE receipt_items (receipts INTEGER NOT NULL REFERENCES receipts (id), receipts_key INTEGER NOT NULL, label TEXT NOT NULL);
        CREATE TABLE stocks (warehouse VARCHAR(20) NOT NULL, sku VARCHAR(20) NOT NULL, quantity INTEGER NOT NULL, version BIGINT NOT NULL, PRIMARY KEY (warehouse, sku));
        CREATE TABLE stock_moves (
            stocks_warehouse VARCHAR(20) NOT NULL, stocks_sku VARCHAR(20) NOT NULL, stocks_key INTEGER NOT NULL, delta INTEGER NOT NULL,
            FOREIGN KEY (stocks_warehouse, stocks_sku) REFERENCES stocks (warehouse, sku));
        CREATE TABLE documents (id UUID PRIMARY KEY, title TEXT NOT NULL)
        """;
}

[Collection("Postgres")]
public sealed class PostgreSqlAggregateTests(PostgresContainerFixture fixture) : AggregateTests
{
    protected override AggregateDatabase CreateDatabase() => new PostgreSqlAggregateDatabase(fixture);

    [SkippableFact]
    public async Task Sequence_supplies_the_ID_before_the_insert()
    {
        Skip.If(fixture.SkipReason != null, fixture.SkipReason);
        await using var connection = await fixture.OpenAsync();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE IF EXISTS tickets; DROP SEQUENCE IF EXISTS ticket_seq; CREATE SEQUENCE ticket_seq START 100; CREATE TABLE tickets (id INTEGER PRIMARY KEY, title TEXT NOT NULL)";
            await command.ExecuteNonQueryAsync();
        }
        var saved = await new TicketRepository(connection).SaveAllAsync(new[] { new Ticket(0, "a"), new Ticket(0, "b") });
        Assert.Equal(new[] { 100, 101 }, saved.Select(t => t.Id));
    }

    [SkippableFact]
    public async Task Pessimistic_lock_blocks_another_connection()
    {
        Skip.If(fixture.SkipReason != null, fixture.SkipReason);
        await using var owner = await fixture.OpenAsync();
        await using var other = await fixture.OpenAsync();
        await using (var command = owner.CreateCommand())
        {
            command.CommandText = "DROP TABLE IF EXISTS tickets; CREATE TABLE tickets (id INTEGER PRIMARY KEY, title TEXT NOT NULL); INSERT INTO tickets VALUES (1, 'a')";
            await command.ExecuteNonQueryAsync();
        }
        await using (await NullcoTransaction.BeginAsync(owner))
        {
            Assert.NotNull(new TicketRepository(owner).FindByTitle("a"));
            await using var probe = other.CreateCommand();
            probe.CommandText = "SELECT id FROM tickets WHERE id = 1 FOR UPDATE NOWAIT";
            var error = await Assert.ThrowsAsync<PostgresException>(() => probe.ExecuteScalarAsync());
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
        }
    }
}

[NullcoTable("tickets")]
public sealed record Ticket([NullcoSequence("ticket_seq")] int Id, string Title);

[NullcoDialect("PostgreSql")]
public partial class TicketRepository(DbConnection connection) : IAsyncCrudRepository<Ticket, int>
{
    private readonly DbConnection _connection = connection;

    [NullcoLock(NullcoLockMode.PessimisticWrite)]
    public partial Ticket? FindByTitle(string title);
}
