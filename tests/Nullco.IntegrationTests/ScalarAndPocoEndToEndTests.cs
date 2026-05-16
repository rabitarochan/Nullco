using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

public class ScalarAndPocoEndToEndTests
{
    private static async Task<SqliteConnection> OpenSeededAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL);";
            await ddl.ExecuteNonQueryAsync();
        }
        await using (var seed = conn.CreateCommand())
        {
            seed.CommandText = "INSERT INTO users (id, name, email) VALUES (1, 'alice', 'alice@example.com'), (2, 'bob', NULL);";
            await seed.ExecuteNonQueryAsync();
        }
        return conn;
    }

    [Fact]
    public async Task Scalar_count_returns_row_count()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new UserRepository(conn);

        Assert.Equal(2, repo.Count());
    }

    [Fact]
    public async Task Scalar_nullable_string_returns_value_or_null()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new UserRepository(conn);

        Assert.Equal("alice", repo.FindName(1));
        Assert.Null(repo.FindName(999));
    }

    [Fact]
    public async Task Poco_insert_expands_to_property_bindings_and_returns_rowcount()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new UserRepository(conn);

        var inserted = repo.Insert(new User(3, "carol", "carol@example.com"));
        Assert.Equal(1, inserted);
        Assert.Equal(3, repo.Count());

        var found = repo.FindById(3);
        Assert.NotNull(found);
        Assert.Equal("carol", found!.Name);
        Assert.Equal("carol@example.com", found.Email);
    }

    [Fact]
    public async Task Poco_insert_handles_nullable_property_with_dbnull()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new UserRepository(conn);

        var inserted = repo.Insert(new User(4, "dave", Email: null));
        Assert.Equal(1, inserted);

        var found = repo.FindById(4);
        Assert.NotNull(found);
        Assert.Null(found!.Email);
    }

    [Fact]
    public async Task NonQuery_delete_returns_rowcount()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new UserRepository(conn);

        Assert.Equal(1, repo.Delete(2));
        Assert.Equal(0, repo.Delete(999));
        Assert.Equal(1, repo.Count());
    }

    [Fact]
    public async Task Task_returning_async_update_persists_change()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new UserRepository(conn);

        await repo.UpdateNameAsync(1, "alice2", CancellationToken.None);
        Assert.Equal("alice2", repo.FindName(1));
    }
}
