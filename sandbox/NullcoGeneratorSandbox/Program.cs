using Nullco.Abstractions;
using Microsoft.Data.Sqlite;
using NullcoGeneratorSandbox;

await using var conn = new SqliteConnection("Data Source=:memory:");
await conn.OpenAsync();

await using (var ddl = conn.CreateCommand())
{
    ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL);";
    await ddl.ExecuteNonQueryAsync();
}

await using (var insert = conn.CreateCommand())
{
    insert.CommandText = "INSERT INTO users (id, name, email) VALUES (1, 'alice', 'alice@example.com'), (2, 'bob', NULL), (3, 'carol', 'carol@example.com');";
    await insert.ExecuteNonQueryAsync();
}

var repo = new UserRepository(conn);

var u1 = repo.FindById(1);
Console.WriteLine($"sync FindById(1)  -> {u1}");

var u2 = await repo.FindByIdAsync(2, CancellationToken.None);
Console.WriteLine($"async FindByIdAsync(2) -> {u2}");

var missingSync = repo.FindById(999);
Console.WriteLine($"sync FindById(999) -> {(missingSync is null ? "missing -> null" : missingSync.ToString())}");

var missingAsync = await repo.FindByIdAsync(999, CancellationToken.None);
Console.WriteLine($"async FindByIdAsync(999) -> {(missingAsync is null ? "missing(async) -> null" : missingAsync.ToString())}");

var all = repo.All();
Console.WriteLine($"All() -> [{string.Join(", ", all)}]");

var byIds = repo.ByIds(new[] { 1, 3 });
Console.WriteLine($"ByIds([1, 3]) -> [{string.Join(", ", byIds)}]");

Console.WriteLine("StreamAll() ->");
await foreach (var u in repo.StreamAll(CancellationToken.None))
{
    Console.WriteLine($"  {u}");
}

Console.WriteLine($"Count() -> {repo.Count()}");
Console.WriteLine($"FindName(1) -> {repo.FindName(1)}");
Console.WriteLine($"FindName(999) -> {(repo.FindName(999) is null ? "null" : repo.FindName(999))}");

var inserted = repo.Insert(new User(4, "dave", "dave@example.com"));
Console.WriteLine($"Insert(dave) -> {inserted} row(s)");

var deleted = repo.Delete(2);
Console.WriteLine($"Delete(2) -> {deleted} row(s)");

await repo.UpdateNameAsync(1, "alice2", CancellationToken.None);
Console.WriteLine($"UpdateNameAsync(1, 'alice2') -> name now '{repo.FindName(1)}'");

Console.WriteLine($"Count() after mods -> {repo.Count()}");

// 集約の永続化 (Spring Data JDBC 相当)
await using (var ddl = conn.CreateCommand())
{
    ddl.CommandText = """
        CREATE TABLE orders (
            id INTEGER PRIMARY KEY AUTOINCREMENT, customer TEXT NOT NULL, version INTEGER NOT NULL,
            ship_street TEXT NOT NULL, ship_city TEXT NOT NULL);
        CREATE TABLE order_lines (orders INTEGER NOT NULL REFERENCES orders (id), orders_key INTEGER NOT NULL, sku TEXT NOT NULL, quantity INTEGER NOT NULL);
        """;
    await ddl.ExecuteNonQueryAsync();
}

var orders = new OrderRepository(conn);
var order = await orders.SaveAsync(new Order
{
    Customer = "alice",
    ShipTo = new Address("1-1", "Tokyo"),
    Lines = { new OrderLine("pen", 2), new OrderLine("ink", 1) },
});
order.Lines.RemoveAt(1);
await orders.SaveAsync(order);
var found = await orders.FindByShipToCityOrderByIdDescAsync("Tokyo");
Console.WriteLine($"Order {found[0].Id} (version {found[0].Version}) -> [{string.Join(", ", found[0].Lines)}]");
Console.WriteLine($"SearchAsync -> {(await orders.SearchAsync("al", "Tokyo")).Count}, FindRawAsync -> {(await orders.FindRawAsync("alice")).Count}");

await using (var transaction = await NullcoTransaction.BeginAsync(conn))
{
    await orders.DeleteAllAsync();
    Console.WriteLine($"Count() in transaction -> {await orders.CountAsync()}");
}
Console.WriteLine($"Count() after rollback -> {await orders.CountAsync()}");
