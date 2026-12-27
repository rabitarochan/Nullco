using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Nullco.Abstractions;
using Nullco.IntegrationTests.SqlServer;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>SqlServer 向けの repository。 dialect はコンパイル時に決まるため、 DB ごとに宣言する。</summary>
[NullcoDialect("SqlServer")]
public partial class SqlServerOrderRepository(DbConnection connection, AggregateContext context) : IOrderRepository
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

[NullcoDialect("SqlServer")]
public partial class SqlServerMemberRepository(DbConnection connection) : IMemberRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("SqlServer")]
public partial class SqlServerStockRepository(DbConnection connection) : IStockRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("SqlServer")]
public partial class SqlServerDocumentRepository(DbConnection connection) : IDocumentRepository
{
    private readonly DbConnection _connection = connection;
}

public sealed class SqlServerAggregateDatabase(SqlServerContainerFixture fixture) : AggregateDatabase
{
    public override DbConnection CreateConnection() => new SqlConnection(fixture.ConnectionString);

    public override string? SkipReason => fixture.SkipReason;

    public override IOrderRepository Orders => new SqlServerOrderRepository(Connection, Context);

    public override IMemberRepository Members => new SqlServerMemberRepository(Connection);

    public override IStockRepository Stocks => new SqlServerStockRepository(Connection);

    public override IDocumentRepository Documents => new SqlServerDocumentRepository(Connection);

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
        CREATE TABLE members (id INTEGER IDENTITY PRIMARY KEY, name NVARCHAR(200) NOT NULL, email NVARCHAR(200) NULL, age INTEGER NOT NULL, is_active BIT NOT NULL);
        CREATE TABLE purchase_orders (
            id BIGINT IDENTITY PRIMARY KEY, customer NVARCHAR(200) NOT NULL, status INTEGER NOT NULL, total DECIMAL(10, 2) NOT NULL,
            due_on DATE NULL, tracking_code UNIQUEIDENTIFIER NOT NULL, attachment VARBINARY(MAX) NULL,
            ship_street NVARCHAR(200) NOT NULL, ship_city NVARCHAR(200) NOT NULL, bill_street NVARCHAR(200) NULL, bill_city NVARCHAR(200) NULL,
            approved_by INTEGER NULL REFERENCES members (id), version INTEGER NOT NULL,
            created_at DATETIMEOFFSET NOT NULL, updated_at DATETIMEOFFSET NOT NULL, created_by NVARCHAR(200) NULL, updated_by NVARCHAR(200) NULL,
            channel NVARCHAR(200) NOT NULL, region VARCHAR(200) DEFAULT 'jp');
        CREATE TABLE order_lines (
            purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), purchase_orders_key INTEGER NOT NULL,
            sku NVARCHAR(200) NOT NULL, quantity INTEGER NOT NULL, PRIMARY KEY (purchase_orders, purchase_orders_key));
        CREATE TABLE line_discounts (
            purchase_orders BIGINT NOT NULL, purchase_orders_key INTEGER NOT NULL, order_lines_key INTEGER NOT NULL,
            code NVARCHAR(200) NOT NULL, amount DECIMAL(10, 2) NOT NULL,
            FOREIGN KEY (purchase_orders, purchase_orders_key) REFERENCES order_lines (purchase_orders, purchase_orders_key));
        CREATE TABLE order_tags (purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), label NVARCHAR(200) NOT NULL);
        CREATE TABLE order_notes (order_id BIGINT NOT NULL REFERENCES purchase_orders (id), lang VARCHAR(10) NOT NULL, body NVARCHAR(200) NOT NULL);
        CREATE TABLE receipts (id INTEGER IDENTITY PRIMARY KEY, purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), number NVARCHAR(200) NOT NULL);
        CREATE TABLE receipt_items (receipts INTEGER NOT NULL REFERENCES receipts (id), receipts_key INTEGER NOT NULL, label NVARCHAR(200) NOT NULL);
        CREATE TABLE stocks (warehouse VARCHAR(20) NOT NULL, sku VARCHAR(20) NOT NULL, quantity INTEGER NOT NULL, version BIGINT NOT NULL, PRIMARY KEY (warehouse, sku));
        CREATE TABLE stock_moves (
            stocks_warehouse VARCHAR(20) NOT NULL, stocks_sku VARCHAR(20) NOT NULL, stocks_key INTEGER NOT NULL, delta INTEGER NOT NULL,
            FOREIGN KEY (stocks_warehouse, stocks_sku) REFERENCES stocks (warehouse, sku));
        CREATE TABLE documents (id UNIQUEIDENTIFIER PRIMARY KEY, title NVARCHAR(200) NOT NULL)
        """;
}

[Collection("SqlServer")]
public sealed class SqlServerAggregateTests(SqlServerContainerFixture fixture) : AggregateTests
{
    protected override AggregateDatabase CreateDatabase() => new SqlServerAggregateDatabase(fixture);
}
