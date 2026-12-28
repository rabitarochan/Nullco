using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Nullco.IntegrationTests.Postgres;
using Nullco.IntegrationTests.SqlServer;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>SQL を書いたメソッドで、 どの DB でも同じ値を渡して読み戻せることを確認する。</summary>
public abstract class ValueRowTests : IAsyncLifetime
{
    private static readonly DateOnly Day = new(2026, 1, 2);
    private static readonly Guid Token = new("00112233-4455-6677-8899-aabbccddeeff");

    private AggregateDatabase _db = null!;

    protected abstract AggregateDatabase CreateDatabase();

    protected abstract IValueRowQueries Queries(DbConnection connection);

    protected abstract string Schema { get; }

    public async Task InitializeAsync()
    {
        _db = CreateDatabase();
        await _db.InitializeAsync();
        if (_db.SkipReason is not null) return;
        foreach (var statement in Schema.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            await using var command = _db.Connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private IValueRowQueries Seed()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var queries = Queries(_db.Connection);
        Assert.Equal(1, queries.Insert(new ValueRow
        {
            Id = 1, Held = Day, Clock = new TimeOnly(3, 4, 5), Moment = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(9)),
            Qty = 4_000_000_000, Big = 10_000_000_000, Small = -5, Kind = ItemKind.Last, Token = Token, Data = [1, 2, 3], Note = "a",
        }));
        Assert.Equal(1, queries.Insert(new ValueRow { Id = 2 }));
        return queries;
    }

    [SkippableFact]
    public void Values_and_nulls_round_trip()
    {
        var rows = Seed().All();

        var full = rows[0];
        Assert.Equal((Day, new TimeOnly(3, 4, 5)), (full.Held, full.Clock));
        Assert.Equal(new DateTime(2026, 1, 1, 18, 4, 5), full.Moment!.Value.UtcDateTime);
        Assert.Equal((4_000_000_000u, 10_000_000_000ul), (full.Qty, full.Big));
        Assert.Equal(((sbyte)-5, ItemKind.Last), (full.Small, full.Kind));
        Assert.Equal((Token, "a"), (full.Token, full.Note));
        Assert.Equal(new byte[] { 1, 2, 3 }, full.Data);
        var empty = rows[1];
        Assert.True(empty is { Id: 2, Held: null, Clock: null, Moment: null, Qty: null, Big: null, Small: null, Kind: null, Token: null, Data: null, Note: null });
    }

    [SkippableFact]
    public void Single_values_of_every_type_are_read()
    {
        var queries = Seed();

        Assert.Equal(Day, queries.Held(1));
        Assert.Null(queries.Held(2));
        Assert.Equal(new TimeOnly(3, 4, 5), queries.Clock(1));
        Assert.Equal(new DateTime(2026, 1, 1, 18, 4, 5), queries.Moment(1).UtcDateTime);
        Assert.Equal(ItemKind.Last, queries.Kind(1));
        Assert.Equal(Token, queries.Token(1));
        Assert.Equal(new byte[] { 1, 2, 3 }, queries.Data(1));
        Assert.Null(queries.Data(2));
        Assert.Throws<InvalidOperationException>(() => queries.Token(2));
    }

    [SkippableFact]
    public void Lists_match_and_empty_lists_match_nothing()
    {
        var queries = Seed();

        Assert.Equal([1], queries.ByIds([1, 9]));
        Assert.Equal([2], queries.ExceptIds(new HashSet<long> { 1 }));
        Assert.Equal([1], queries.ByNotes(["a"]));
        Assert.Equal([1], queries.ByDates([Day]));
        Assert.Equal([1], queries.ByTokens([Token]));
        Assert.Equal([1], queries.ByKinds([ItemKind.Last]));

        Assert.Empty(queries.ByIds([]));
        Assert.Empty(queries.ByIds(null));
        Assert.Equal([1, 2], queries.ExceptIds(Enumerable.Empty<long>()));
        Assert.Equal([1, 2], queries.ExceptIds(null));
        Assert.Empty(queries.ByNotes([]));
        Assert.Empty(queries.ByDates([]));
        Assert.Empty(queries.ByTokens([]));
        Assert.Empty(queries.ByKinds([]));
    }

    [SkippableFact]
    public async Task Arrays_and_bytes_can_be_arguments()
    {
        var queries = Seed();

        Assert.Equal([1], await queries.ByData([1, 2, 3], 1, 2));
        Assert.Empty(await queries.ByData([1, 2, 3], 2));
        Assert.Empty(await queries.ByData([1, 2, 3]));
        Assert.Empty(await queries.ByData([9], 1, 2));
    }

    [SkippableFact]
    public void Null_arguments_can_be_tested_in_SQL()
    {
        var queries = Seed();

        Assert.Equal([1], queries.ByDate(Day, new TimeOnly(3, 4, 5)));
        Assert.Equal([1, 2], queries.Search(null, null, null));
        Assert.Equal([1], queries.Search(Day, "a", ItemKind.Last));
        Assert.Empty(queries.Search(Day, null, ItemKind.First));
    }

    [SkippableFact]
    public void An_argument_wins_over_a_property_of_the_same_name()
    {
        var queries = Seed();

        Assert.Equal(1, queries.Rename(2, new ValueRow { Id = 1, Note = "b" }));
        Assert.Equal(["a", "b"], queries.All().Select(r => r.Note));
    }

    [SkippableFact]
    public void A_paged_query_may_end_with_a_semicolon()
    {
        var page = Seed().Paged(1, 1);

        Assert.Equal((2, 2), (page.TotalCount, page.Items.Single().Id));
    }
}

public sealed class SqliteValueRowTests : ValueRowTests
{
    protected override AggregateDatabase CreateDatabase() => new SqliteAggregateDatabase();

    protected override IValueRowQueries Queries(DbConnection connection) => new SqliteValueRowRepository(connection);

    protected override string Schema => """
        DROP TABLE IF EXISTS value_rows;
        CREATE TABLE value_rows (
            id INTEGER PRIMARY KEY, held TEXT NULL, clock TEXT NULL, moment TEXT NULL, qty INTEGER NULL, big INTEGER NULL,
            small INTEGER NULL, kind INTEGER NULL, token TEXT NULL, data BLOB NULL, note TEXT NULL)
        """;
}

[Collection("Postgres")]
public sealed class PostgreSqlValueRowTests(PostgresContainerFixture fixture) : ValueRowTests
{
    protected override AggregateDatabase CreateDatabase() => new PostgreSqlAggregateDatabase(fixture);

    protected override IValueRowQueries Queries(DbConnection connection) => new PostgreSqlValueRowRepository(connection);

    protected override string Schema => """
        DROP TABLE IF EXISTS value_rows;
        CREATE TABLE value_rows (
            id BIGINT PRIMARY KEY, held DATE NULL, clock TIME NULL, moment TIMESTAMPTZ NULL, qty BIGINT NULL, big NUMERIC(20) NULL,
            small SMALLINT NULL, kind BIGINT NULL, token UUID NULL, data BYTEA NULL, note TEXT NULL)
        """;
}

[Collection("MySql")]
public sealed class MySqlValueRowTests : ValueRowTests
{
    protected override AggregateDatabase CreateDatabase() => new MySqlAggregateDatabase();

    protected override IValueRowQueries Queries(DbConnection connection) => new MySqlValueRowRepository(connection);

    protected override string Schema => """
        DROP TABLE IF EXISTS value_rows;
        CREATE TABLE value_rows (
            id BIGINT PRIMARY KEY, held DATE NULL, clock TIME NULL, moment DATETIME(6) NULL, qty INT UNSIGNED NULL, big BIGINT UNSIGNED NULL,
            small TINYINT NULL, kind INT UNSIGNED NULL, token CHAR(36) NULL, data BLOB NULL, note VARCHAR(50) NULL)
        """;
}

[Collection("SqlServer")]
public sealed class SqlServerValueRowTests(SqlServerContainerFixture fixture) : ValueRowTests
{
    protected override AggregateDatabase CreateDatabase() => new SqlServerAggregateDatabase(fixture);

    protected override IValueRowQueries Queries(DbConnection connection) => new SqlServerValueRowRepository(connection);

    protected override string Schema => """
        DROP TABLE IF EXISTS value_rows;
        CREATE TABLE value_rows (
            id BIGINT PRIMARY KEY, held DATE NULL, clock TIME NULL, moment DATETIMEOFFSET NULL, qty BIGINT NULL, big DECIMAL(20) NULL,
            small SMALLINT NULL, kind BIGINT NULL, token UNIQUEIDENTIFIER NULL, data VARBINARY(MAX) NULL, note NVARCHAR(50) NULL)
        """;
}
