using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Nullco.NetFrameworkSample;

namespace Nullco.IntegrationTests;

/// <summary>
/// .NET Framework と同じ API に合わせて netstandard2.0 でコンパイルした repository を実行する。
/// net48 でコンパイルできることは Nullco.NetFrameworkSample の build で確認する。
/// </summary>
public class NetFrameworkEndToEndTests
{
    private static async Task<SqliteConnection> OpenAsync(string connectionString = "Data Source=:memory:")
    {
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var ddl = connection.CreateCommand();
        ddl.CommandText = """
            CREATE TABLE notes (id INTEGER PRIMARY KEY, title TEXT NOT NULL);
            INSERT INTO notes (id, title) VALUES (1, 'one'), (2, 'two'), (3, 'three');
            """;
        await ddl.ExecuteNonQueryAsync();
        return connection;
    }

    [Fact]
    public async Task Async_queries_run_when_compiled_for_netstandard20()
    {
        await using var connection = await OpenAsync();
        var repo = new NoteRepository(connection, NullLogger.Instance);

        await repo.InsertAsync(4, "four");
        Assert.Equal(1, await repo.DeleteAsync(1));
        Assert.Equal(3, await repo.CountAsync());
        Assert.Equal("two", (await repo.FindAsync(2))!.Title);
        Assert.Null(await repo.FindAsync(1));
        Assert.Equal(["two", "four"], (await repo.FindAllAsync([2, 4])).Select(n => n.Title));

        var page = await repo.FindPageAsync(pageSize: 2, pageIndex: 1);
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(["four"], page.Items.Select(n => n.Title));

        var streamed = new List<string>();
        await foreach (var note in repo.StreamAsync())
        {
            streamed.Add(note.Title);
        }
        Assert.Equal(["two", "three", "four"], streamed);
    }

    [Fact]
    public async Task Async_query_closes_the_connection_it_created()
    {
        const string shared = "Data Source=netframework-factory;Mode=Memory;Cache=Shared";
        await using var keepAlive = await OpenAsync(shared);
        SqliteConnection? created = null;
        var repo = new NoteFactoryRepository(() => created = new SqliteConnection(shared));

        Assert.Equal(3, (await repo.FindAllAsync()).Count);
        Assert.Equal(ConnectionState.Closed, created!.State);
    }

    [Fact]
    public async Task Async_aggregate_repository_runs_when_compiled_for_netstandard20()
    {
        await using var connection = await OpenAsync();
        var repo = new NoteAggregateRepository(connection);

        var saved = await repo.SaveAsync(new Note { Title = "four" });

        Assert.Equal("four", (await repo.FindByIdAsync(saved.Id))!.Title);
        Assert.Equal(saved.Id, Assert.Single(await repo.FindTitledAsync("four")).Id);
    }
}
