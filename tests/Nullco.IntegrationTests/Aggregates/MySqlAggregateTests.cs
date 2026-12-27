using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>MySql 向けの repository。 dialect はコンパイル時に決まるため、 DB ごとに宣言する。</summary>
[NullcoDialect("MySql")]
public partial class MySqlOrderRepository(DbConnection connection, AggregateContext context) : IOrderRepository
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

[NullcoDialect("MySql")]
public partial class MySqlMemberRepository(DbConnection connection) : IMemberRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("MySql")]
public partial class MySqlStockRepository(DbConnection connection) : IStockRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("MySql")]
public partial class MySqlDocumentRepository(DbConnection connection) : IDocumentRepository
{
    private readonly DbConnection _connection = connection;
}

public sealed class MySqlAggregateDatabase : AggregateDatabase
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("NULLCO_TEST_MYSQL");

    public override DbConnection CreateConnection() => new MySqlConnection(ConnectionString);

    public override string? SkipReason => ConnectionString is null ? "NULLCO_TEST_MYSQL is not set" : null;

    public override IOrderRepository Orders => new MySqlOrderRepository(Connection, Context);

    public override IMemberRepository Members => new MySqlMemberRepository(Connection);

    public override IStockRepository Stocks => new MySqlStockRepository(Connection);

    public override IDocumentRepository Documents => new MySqlDocumentRepository(Connection);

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
        CREATE TABLE members (id INTEGER AUTO_INCREMENT PRIMARY KEY, name VARCHAR(200) NOT NULL, email VARCHAR(200) NULL, age INTEGER NOT NULL, is_active BOOLEAN NOT NULL);
        CREATE TABLE purchase_orders (
            id BIGINT AUTO_INCREMENT PRIMARY KEY, customer VARCHAR(200) NOT NULL, status INTEGER NOT NULL, total DECIMAL(10, 2) NOT NULL,
            due_on DATE NULL, tracking_code CHAR(36) NOT NULL, attachment BLOB NULL,
            ship_street VARCHAR(200) NOT NULL, ship_city VARCHAR(200) NOT NULL, bill_street VARCHAR(200) NULL, bill_city VARCHAR(200) NULL,
            approved_by INTEGER NULL REFERENCES members (id), version INTEGER NOT NULL,
            created_at DATETIME(6) NOT NULL, updated_at DATETIME(6) NOT NULL, created_by VARCHAR(200) NULL, updated_by VARCHAR(200) NULL,
            channel VARCHAR(200) NOT NULL, region VARCHAR(200) DEFAULT 'jp');
        CREATE TABLE order_lines (
            purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), purchase_orders_key INTEGER NOT NULL,
            sku VARCHAR(200) NOT NULL, quantity INTEGER NOT NULL, PRIMARY KEY (purchase_orders, purchase_orders_key));
        CREATE TABLE line_discounts (
            purchase_orders BIGINT NOT NULL, purchase_orders_key INTEGER NOT NULL, order_lines_key INTEGER NOT NULL,
            code VARCHAR(200) NOT NULL, amount DECIMAL(10, 2) NOT NULL,
            FOREIGN KEY (purchase_orders, purchase_orders_key) REFERENCES order_lines (purchase_orders, purchase_orders_key));
        CREATE TABLE order_tags (purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), label VARCHAR(200) NOT NULL);
        CREATE TABLE order_notes (order_id BIGINT NOT NULL REFERENCES purchase_orders (id), lang VARCHAR(10) NOT NULL, body VARCHAR(200) NOT NULL);
        CREATE TABLE receipts (id INTEGER AUTO_INCREMENT PRIMARY KEY, purchase_orders BIGINT NOT NULL REFERENCES purchase_orders (id), number VARCHAR(200) NOT NULL);
        CREATE TABLE receipt_items (receipts INTEGER NOT NULL REFERENCES receipts (id), receipts_key INTEGER NOT NULL, label VARCHAR(200) NOT NULL);
        CREATE TABLE stocks (warehouse VARCHAR(20) NOT NULL, sku VARCHAR(20) NOT NULL, quantity INTEGER NOT NULL, version BIGINT NOT NULL, PRIMARY KEY (warehouse, sku));
        CREATE TABLE stock_moves (
            stocks_warehouse VARCHAR(20) NOT NULL, stocks_sku VARCHAR(20) NOT NULL, stocks_key INTEGER NOT NULL, delta INTEGER NOT NULL,
            FOREIGN KEY (stocks_warehouse, stocks_sku) REFERENCES stocks (warehouse, sku));
        CREATE TABLE documents (id CHAR(36) PRIMARY KEY, title VARCHAR(200) NOT NULL)
        """;
}

[Collection("MySql")]
public sealed class MySqlAggregateTests : AggregateTests
{
    protected override AggregateDatabase CreateDatabase() => new MySqlAggregateDatabase();
}
