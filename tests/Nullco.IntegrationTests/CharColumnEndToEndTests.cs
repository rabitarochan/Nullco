using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

/// <summary>
/// v3.4 PR#23 Bug 1 (N-9): char column を TextStored 経路で読み出す際、 DB 側が空文字 ('') を返しても
/// IndexOutOfRangeException にならず '\0' (default) として読めることを実機で確認する。
/// </summary>
public class CharColumnEndToEndTests
{
    private static async Task<SqliteConnection> OpenSeededAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var ddl = conn.CreateCommand();
        ddl.CommandText = "CREATE TABLE char_flags (id INTEGER PRIMARY KEY, flag TEXT NOT NULL);";
        await ddl.ExecuteNonQueryAsync();
        return conn;
    }

    [Fact]
    public async Task Reading_char_from_empty_string_column_returns_default_without_exception()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new CharFlagRepository(conn);

        repo.Insert(1, string.Empty);

        var loaded = repo.FindById(1);

        Assert.NotNull(loaded);
        Assert.Equal('\0', loaded!.Flag);
    }

    [Fact]
    public async Task Reading_char_from_one_character_column_returns_that_character()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new CharFlagRepository(conn);

        repo.Insert(2, "Y");

        var loaded = repo.FindById(2);

        Assert.NotNull(loaded);
        Assert.Equal('Y', loaded!.Flag);
    }
}
