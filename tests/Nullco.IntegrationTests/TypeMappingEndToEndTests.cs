using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

public class TypeMappingEndToEndTests
{
    private static async Task<SqliteConnection> OpenSeededAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var ddl = conn.CreateCommand();
        ddl.CommandText = """
            CREATE TABLE typed_entities (
                id INTEGER PRIMARY KEY,
                status INTEGER NOT NULL,
                external_id TEXT NOT NULL,
                date_of_birth TEXT NOT NULL,
                start_time TEXT NOT NULL,
                created_at TEXT NOT NULL,
                optional_status INTEGER NULL,
                optional_external_id TEXT NULL
            );
            """;
        await ddl.ExecuteNonQueryAsync();
        return conn;
    }

    [Fact]
    public async Task Enum_round_trips_via_INTEGER_storage()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new TypedRepository(conn);
        var guid = System.Guid.NewGuid();
        var date = new System.DateOnly(1990, 1, 2);
        var time = new System.TimeOnly(13, 45, 30);
        var ts = new System.DateTimeOffset(2026, 5, 16, 9, 0, 0, System.TimeSpan.FromHours(9));

        repo.Insert(1, AccountStatus.Suspended, guid, date, time, ts, AccountStatus.Closed, null);
        var loaded = repo.FindById(1);

        Assert.NotNull(loaded);
        Assert.Equal(AccountStatus.Suspended, loaded!.Status);
        Assert.Equal(AccountStatus.Closed, loaded.OptionalStatus);
    }

    [Fact]
    public async Task Guid_round_trips_via_TEXT_storage()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new TypedRepository(conn);
        var guid = System.Guid.NewGuid();
        var optional = System.Guid.NewGuid();

        repo.Insert(
            2, AccountStatus.Active, guid,
            new System.DateOnly(2000, 12, 31),
            new System.TimeOnly(0, 0, 0),
            System.DateTimeOffset.UtcNow,
            null, optional);
        var loaded = repo.FindById(2);

        Assert.NotNull(loaded);
        Assert.Equal(guid, loaded!.ExternalId);
        Assert.Equal(optional, loaded.OptionalExternalId);
    }

    [Fact]
    public async Task DateOnly_round_trips_via_TEXT_storage_with_yyyy_MM_dd()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new TypedRepository(conn);
        var date = new System.DateOnly(1985, 7, 4);

        repo.Insert(
            3, AccountStatus.Active, System.Guid.NewGuid(),
            date,
            new System.TimeOnly(12, 0, 0),
            System.DateTimeOffset.UtcNow,
            null, null);
        var loaded = repo.FindById(3);

        Assert.NotNull(loaded);
        Assert.Equal(date, loaded!.DateOfBirth);
    }

    [Fact]
    public async Task TimeOnly_round_trips_via_TEXT_storage_with_HHmmssfffffff()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new TypedRepository(conn);
        var time = new System.TimeOnly(23, 59, 58, 123).Add(System.TimeSpan.FromTicks(4567));

        repo.Insert(
            4, AccountStatus.Active, System.Guid.NewGuid(),
            new System.DateOnly(2025, 1, 1),
            time,
            System.DateTimeOffset.UtcNow,
            null, null);
        var loaded = repo.FindById(4);

        Assert.NotNull(loaded);
        Assert.Equal(time, loaded!.StartTime);
    }

    [Fact]
    public async Task DateTimeOffset_round_trips_via_TEXT_storage_with_O_format_preserving_offset()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new TypedRepository(conn);
        var ts = new System.DateTimeOffset(2026, 5, 16, 9, 0, 0, System.TimeSpan.FromHours(9));

        repo.Insert(
            5, AccountStatus.Active, System.Guid.NewGuid(),
            new System.DateOnly(2025, 1, 1),
            new System.TimeOnly(0, 0, 0),
            ts,
            null, null);
        var loaded = repo.FindById(5);

        Assert.NotNull(loaded);
        Assert.Equal(ts, loaded!.CreatedAt);
        Assert.Equal(ts.Offset, loaded.CreatedAt.Offset);
    }

    [Fact]
    public async Task Nullable_value_types_persist_DBNull_and_read_back_as_null()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new TypedRepository(conn);

        repo.Insert(
            6, AccountStatus.Active, System.Guid.NewGuid(),
            new System.DateOnly(2025, 1, 1),
            new System.TimeOnly(0, 0, 0),
            System.DateTimeOffset.UtcNow,
            optionalStatus: null,
            optionalExternalId: null);
        var loaded = repo.FindById(6);

        Assert.NotNull(loaded);
        Assert.Null(loaded!.OptionalStatus);
        Assert.Null(loaded.OptionalExternalId);
    }

    [Fact]
    public async Task Collection_returns_multiple_typed_entities_in_order()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new TypedRepository(conn);
        var g1 = System.Guid.NewGuid();
        var g2 = System.Guid.NewGuid();

        repo.Insert(11, AccountStatus.Active, g1,
            new System.DateOnly(1990, 1, 1),
            new System.TimeOnly(8, 0, 0),
            new System.DateTimeOffset(2026, 1, 1, 0, 0, 0, System.TimeSpan.Zero),
            null, null);
        repo.Insert(12, AccountStatus.Closed, g2,
            new System.DateOnly(1991, 2, 2),
            new System.TimeOnly(9, 0, 0),
            new System.DateTimeOffset(2026, 2, 2, 0, 0, 0, System.TimeSpan.Zero),
            AccountStatus.Suspended, null);

        var all = repo.All();
        Assert.Equal(2, all.Count);
        Assert.Equal(AccountStatus.Active, all[0].Status);
        Assert.Equal(AccountStatus.Closed, all[1].Status);
        Assert.Equal(g1, all[0].ExternalId);
        Assert.Equal(g2, all[1].ExternalId);
        Assert.Equal(AccountStatus.Suspended, all[1].OptionalStatus);
    }
}
