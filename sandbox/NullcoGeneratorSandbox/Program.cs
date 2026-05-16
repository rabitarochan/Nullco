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
    insert.CommandText = "INSERT INTO users (id, name, email) VALUES (1, 'alice', 'alice@example.com'), (2, 'bob', NULL);";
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
