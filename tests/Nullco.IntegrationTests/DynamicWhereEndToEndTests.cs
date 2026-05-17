using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

/// <summary>
/// v3.2 PR#13: 動的 WHERE が Sqlite 実 DB で動作することを End-to-End で確認する。
/// </summary>
public class DynamicWhereEndToEndTests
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
            seed.CommandText = "INSERT INTO users (id, name, email) VALUES "
                             + "(1, 'alice', 'alice@example.com'), "
                             + "(2, 'bob', 'bob@example.com'), "
                             + "(3, 'carol', NULL);";
            await seed.ExecuteNonQueryAsync();
        }
        return conn;
    }

    [Fact]
    public async Task Search_with_name_only_filters_by_name()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereUserRepository(conn);

        var users = repo.Search(name: "alice", email: null);

        Assert.Single(users);
        Assert.Equal(1, users[0].Id);
        Assert.Equal("alice", users[0].Name);
    }

    [Fact]
    public async Task Search_with_email_only_filters_by_email()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereUserRepository(conn);

        var users = repo.Search(name: null, email: "bob@example.com");

        Assert.Single(users);
        Assert.Equal(2, users[0].Id);
    }

    [Fact]
    public async Task Search_with_both_filters_combines_predicates()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereUserRepository(conn);

        var users = repo.Search(name: "alice", email: "alice@example.com");

        Assert.Single(users);
        Assert.Equal(1, users[0].Id);
    }

    [Fact]
    public async Task Search_with_no_filters_returns_all_rows()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereUserRepository(conn);

        var users = repo.Search(name: null, email: null);

        Assert.Equal(3, users.Count);
        Assert.Equal(new[] { 1, 2, 3 }, users.ConvertAll(u => u.Id).ToArray());
    }

    [Fact]
    public async Task Search_with_both_filters_no_match_returns_empty()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereUserRepository(conn);

        var users = repo.Search(name: "nobody", email: "nobody@example.com");

        Assert.Empty(users);
    }
}
