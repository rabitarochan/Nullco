# Nullco

[![NuGet](https://img.shields.io/nuget/vpre/Nullco.svg)](https://www.nuget.org/packages/Nullco)
[![Tests](https://github.com/rabitarochan/Nullco/actions/workflows/tests.yml/badge.svg?branch=main)](https://github.com/rabitarochan/Nullco/actions/workflows/tests.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

**SQL-first ORM for C#** powered by a Roslyn source generator. Nullco expands `partial` methods into ADO.NET code at compile time — no reflection, no expression-tree compilation, SQL stays next to your code.

Rather than treating `INSERT` or `SELECT` as something to swap out later, Nullco keeps SQL as an attribute living right next to the method that runs it. That "SQL lives beside the code" model is what sets Nullco apart from most other ORMs.

Nullco supports the major RDBMS engines: SQLite, PostgreSQL, SQL Server, MySQL, and Oracle. Switch the `NullcoDialect` MSBuild property to emit dialect-specific SQL from the same attribute. Built-in instrumentation for OpenTelemetry, `ILogger`, and Metrics ships out of the box.

## Installation

```bash
dotnet add package Nullco --prerelease
dotnet add package Nullco.Abstractions --prerelease
```

Set the dialect in your `<PropertyGroup>`:

```xml
<PropertyGroup>
    <NullcoDialect>Sqlite</NullcoDialect>
</PropertyGroup>
```

## Quick start

Define a record and a `partial class` repository:

```csharp
using System.Data.Common;
using Nullco;

namespace MyApp;

public sealed record User(int Id, string Name);

public partial class UserRepository
{
    private readonly DbConnection _connection;
    public UserRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("INSERT INTO users (id, name) VALUES (@id, @name)")]
    public partial int Insert(int id, string name);

    [NullcoQuery("SELECT id, name FROM users WHERE id = @id")]
    public partial User? FindById(int id);
}
```

At build time, the source generator fills in the bodies of the `partial` methods. The emitted code is straightforward ADO.NET — building `DbCommand` instances directly, with no reflection involved.

```csharp
using Microsoft.Data.Sqlite;
using MyApp;

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();

await using (var ddl = connection.CreateCommand())
{
    ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL);";
    await ddl.ExecuteNonQueryAsync();
}

var repo = new UserRepository(connection);
repo.Insert(1, "alice");
var user = repo.FindById(1);
Console.WriteLine($"Found: {user?.Name}"); // Found: alice
```

## Aggregates without SQL

Nullco also implements the Spring Data JDBC programming model. Declare one of the repository contracts and the generator writes the implementation, including child tables, optimistic locking and queries derived from method names:

```csharp
using System.Data.Common;
using Nullco;
using Nullco.Abstractions;

[NullcoTable("orders")]
public class Order
{
    public long Id { get; set; }
    public string Customer { get; set; } = "";
    [NullcoVersion] public int? Version { get; set; }
    [NullcoEmbedded(Prefix = "ship_")] public Address ShipTo { get; set; } = new("", "");
    public List<OrderLine> Lines { get; set; } = new();   // stored in order_lines
}

public sealed record Address(string Street, string City);

[NullcoTable("order_lines")]
public sealed record OrderLine(string Sku, int Quantity);

public interface IOrderRepository : IAsyncPagingAndSortingRepository<Order, long>
{
    Task<IReadOnlyList<Order>> FindByShipToCityOrderByIdDescAsync(string city, CancellationToken cancellationToken = default);
}

public partial class OrderRepository(DbConnection connection) : IOrderRepository
{
    private readonly DbConnection _connection = connection;
}
```

`SaveAsync` inserts or updates the order together with its lines. `[NullcoQuery]` methods can live in the same class. See [Aggregates](docs/site/aggregates.md) for the mapping rules and the comparison with Spring Data JDBC.

## Transactions

The separate `Nullco.Transactions` package runs a method in a transaction, like Spring's `@Transactional`. The begin, commit and rollback code is generated at build time. Nullco repositories, Dapper and plain `DbCommand` code that share the connection join the same transaction.

```csharp
public partial class OrderService(DbTransactionManager transactions, OrderRepository orders, AuditDao audit)
{
    [NullcoTransactional]
    public partial Task PlaceAsync(Order order, CancellationToken cancellationToken);

    private async Task PlaceCoreAsync(Order order, CancellationToken cancellationToken)
    {
        await orders.SaveAsync(order, cancellationToken);
        await audit.WriteAsync("placed");
    }
}
```

See [Transactions](docs/site/transactions.md) for setup and options.

## Documentation

- [Getting Started](docs/site/getting-started.md) — minimal setup walkthrough
- [Aggregates](docs/site/aggregates.md) — repositories in the style of Spring Data JDBC
- [Expressions](docs/site/expressions.md) — C# expressions as query values and conditions
- [Transactions](docs/site/transactions.md) — `[NullcoTransactional]` methods, with or without Nullco
- [Design docs](docs/design/) — design notes (v1 / v2 / v3 / v4)
- [ADR](docs/adr/) — architectural decision records
- [CHANGELOG](CHANGELOG.md)

## Status

Public preview. The API is still gathering feedback before stabilization. Please reach out before adopting in production.

## License

[MIT](LICENSE) © Kengo Asamizu
