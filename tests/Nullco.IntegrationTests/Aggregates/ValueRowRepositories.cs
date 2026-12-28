using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading.Tasks;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Aggregates;

public enum ItemKind : uint { None, First, Last = 4_000_000_000 }

/// <summary>DB ごとに保存形式や driver の対応が違う型の列。</summary>
public sealed class ValueRow
{
    public long Id { get; set; }

    public DateOnly? Held { get; set; }

    public TimeOnly? Clock { get; set; }

    public DateTimeOffset? Moment { get; set; }

    public uint? Qty { get; set; }

    public ulong? Big { get; set; }

    public sbyte? Small { get; set; }

    public ItemKind? Kind { get; set; }

    public Guid? Token { get; set; }

    public byte[]? Data { get; set; }

    public string? Note { get; set; }
}

/// <summary>SQL を書いたメソッドで、 値の受け渡しを確かめる。</summary>
public interface IValueRowQueries
{
    int Insert(ValueRow row);

    int Rename(long id, ValueRow row);

    List<ValueRow> All();

    Page<ValueRow> Paged(int pageSize, int pageIndex);

    List<long> ByDate(DateOnly held, TimeOnly clock);

    List<long> ByIds(IReadOnlyList<long>? ids);

    List<long> ExceptIds(IEnumerable<long>? ids);

    List<long> ByNotes(IReadOnlyList<string> notes);

    List<long> ByDates(IReadOnlyList<DateOnly> dates);

    List<long> ByTokens(IReadOnlyList<Guid> tokens);

    List<long> ByKinds(IReadOnlyList<ItemKind> kinds);

    List<long> Search(DateOnly? held, string? note, ItemKind? kind);

    DateOnly? Held(long id);

    TimeOnly Clock(long id);

    DateTimeOffset Moment(long id);

    ItemKind Kind(long id);

    Guid Token(long id);

    byte[]? Data(long id);

    ValueTask<IReadOnlyList<long>> ByData(byte[] data, params long[] ids);
}

[NullcoDialect("Sqlite")]
public partial class SqliteValueRowRepository(DbConnection connection) : IValueRowQueries
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("INSERT INTO value_rows (id, held, clock, moment, qty, big, small, kind, token, data, note) VALUES (@id, @held, @clock, @moment, @qty, @big, @small, @kind, @token, @data, @note)")]
    public partial int Insert(ValueRow row);

    [NullcoQuery("UPDATE value_rows SET note = @note WHERE id = @id")]
    public partial int Rename(long id, ValueRow row);

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id")]
    public partial List<ValueRow> All();

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id; -- all")]
    public partial Page<ValueRow> Paged(int pageSize, int pageIndex);

    [NullcoQuery("SELECT id FROM value_rows WHERE held = @held AND clock = @clock")]
    public partial List<long> ByDate(DateOnly held, TimeOnly clock);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (@ids)")]
    public partial List<long> ByIds(IReadOnlyList<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE id NOT IN (@ids) ORDER BY id")]
    public partial List<long> ExceptIds(IEnumerable<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE note IN (@notes)")]
    public partial List<long> ByNotes(IReadOnlyList<string> notes);

    [NullcoQuery("SELECT id FROM value_rows WHERE held IN (@dates)")]
    public partial List<long> ByDates(IReadOnlyList<DateOnly> dates);

    [NullcoQuery("SELECT id FROM value_rows WHERE token IN (@tokens)")]
    public partial List<long> ByTokens(IReadOnlyList<Guid> tokens);

    [NullcoQuery("SELECT id FROM value_rows WHERE kind IN (@kinds)")]
    public partial List<long> ByKinds(IReadOnlyList<ItemKind> kinds);

    [NullcoQuery("SELECT id FROM value_rows WHERE (@held IS NULL OR held = @held) AND (@note IS NULL OR note = @note) AND (@kind IS NULL OR kind = @kind) ORDER BY id")]
    public partial List<long> Search(DateOnly? held, string? note, ItemKind? kind);

    [NullcoQuery("SELECT held FROM value_rows WHERE id = @id")]
    public partial DateOnly? Held(long id);

    [NullcoQuery("SELECT clock FROM value_rows WHERE id = @id")]
    public partial TimeOnly Clock(long id);

    [NullcoQuery("SELECT moment FROM value_rows WHERE id = @id")]
    public partial DateTimeOffset Moment(long id);

    [NullcoQuery("SELECT kind FROM value_rows WHERE id = @id")]
    public partial ItemKind Kind(long id);

    [NullcoQuery("SELECT token FROM value_rows WHERE id = @id")]
    public partial Guid Token(long id);

    [NullcoQuery("SELECT data FROM value_rows WHERE id = @id")]
    public partial byte[]? Data(long id);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (SELECT id FROM value_rows WHERE data = @data) AND id IN (@ids)")]
    public partial ValueTask<IReadOnlyList<long>> ByData(byte[] data, params long[] ids);
}

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlValueRowRepository(DbConnection connection) : IValueRowQueries
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("INSERT INTO value_rows (id, held, clock, moment, qty, big, small, kind, token, data, note) VALUES (@id, @held, @clock, @moment, @qty, @big, @small, @kind, @token, @data, @note)")]
    public partial int Insert(ValueRow row);

    [NullcoQuery("UPDATE value_rows SET note = @note WHERE id = @id")]
    public partial int Rename(long id, ValueRow row);

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id")]
    public partial List<ValueRow> All();

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id; -- all")]
    public partial Page<ValueRow> Paged(int pageSize, int pageIndex);

    [NullcoQuery("SELECT id FROM value_rows WHERE held = @held AND clock = @clock")]
    public partial List<long> ByDate(DateOnly held, TimeOnly clock);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (@ids)")]
    public partial List<long> ByIds(IReadOnlyList<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE id NOT IN (@ids) ORDER BY id")]
    public partial List<long> ExceptIds(IEnumerable<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE note IN (@notes)")]
    public partial List<long> ByNotes(IReadOnlyList<string> notes);

    [NullcoQuery("SELECT id FROM value_rows WHERE held IN (@dates)")]
    public partial List<long> ByDates(IReadOnlyList<DateOnly> dates);

    [NullcoQuery("SELECT id FROM value_rows WHERE token IN (@tokens)")]
    public partial List<long> ByTokens(IReadOnlyList<Guid> tokens);

    [NullcoQuery("SELECT id FROM value_rows WHERE kind IN (@kinds)")]
    public partial List<long> ByKinds(IReadOnlyList<ItemKind> kinds);

    [NullcoQuery("SELECT id FROM value_rows WHERE (@held IS NULL OR held = @held) AND (@note IS NULL OR note = @note) AND (@kind IS NULL OR kind = @kind) ORDER BY id")]
    public partial List<long> Search(DateOnly? held, string? note, ItemKind? kind);

    [NullcoQuery("SELECT held FROM value_rows WHERE id = @id")]
    public partial DateOnly? Held(long id);

    [NullcoQuery("SELECT clock FROM value_rows WHERE id = @id")]
    public partial TimeOnly Clock(long id);

    [NullcoQuery("SELECT moment FROM value_rows WHERE id = @id")]
    public partial DateTimeOffset Moment(long id);

    [NullcoQuery("SELECT kind FROM value_rows WHERE id = @id")]
    public partial ItemKind Kind(long id);

    [NullcoQuery("SELECT token FROM value_rows WHERE id = @id")]
    public partial Guid Token(long id);

    [NullcoQuery("SELECT data FROM value_rows WHERE id = @id")]
    public partial byte[]? Data(long id);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (SELECT id FROM value_rows WHERE data = @data) AND id IN (@ids) AND $$it's @x$$ <> '{{1,2}}'")]
    public partial ValueTask<IReadOnlyList<long>> ByData(byte[] data, params long[] ids);
}

[NullcoDialect("MySql")]
public partial class MySqlValueRowRepository(DbConnection connection) : IValueRowQueries
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("INSERT INTO value_rows (id, held, clock, moment, qty, big, small, kind, token, data, note) VALUES (@id, @held, @clock, @moment, @qty, @big, @small, @kind, @token, @data, @note)")]
    public partial int Insert(ValueRow row);

    [NullcoQuery("UPDATE value_rows SET note = @note WHERE id = @id")]
    public partial int Rename(long id, ValueRow row);

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id")]
    public partial List<ValueRow> All();

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id; -- all")]
    public partial Page<ValueRow> Paged(int pageSize, int pageIndex);

    [NullcoQuery("SELECT id FROM value_rows WHERE held = @held AND clock = @clock")]
    public partial List<long> ByDate(DateOnly held, TimeOnly clock);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (@ids)")]
    public partial List<long> ByIds(IReadOnlyList<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE id NOT IN (@ids) ORDER BY id")]
    public partial List<long> ExceptIds(IEnumerable<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE note IN (@notes)")]
    public partial List<long> ByNotes(IReadOnlyList<string> notes);

    [NullcoQuery("SELECT id FROM value_rows WHERE held IN (@dates)")]
    public partial List<long> ByDates(IReadOnlyList<DateOnly> dates);

    [NullcoQuery("SELECT id FROM value_rows WHERE token IN (@tokens)")]
    public partial List<long> ByTokens(IReadOnlyList<Guid> tokens);

    [NullcoQuery("SELECT id FROM value_rows WHERE kind IN (@kinds)")]
    public partial List<long> ByKinds(IReadOnlyList<ItemKind> kinds);

    [NullcoQuery("SELECT id FROM value_rows WHERE (@held IS NULL OR held = @held) AND (@note IS NULL OR note = @note) AND (@kind IS NULL OR kind = @kind) ORDER BY id")]
    public partial List<long> Search(DateOnly? held, string? note, ItemKind? kind);

    [NullcoQuery("SELECT held FROM value_rows WHERE id = @id")]
    public partial DateOnly? Held(long id);

    [NullcoQuery("SELECT clock FROM value_rows WHERE id = @id")]
    public partial TimeOnly Clock(long id);

    [NullcoQuery("SELECT moment FROM value_rows WHERE id = @id")]
    public partial DateTimeOffset Moment(long id);

    [NullcoQuery("SELECT kind FROM value_rows WHERE id = @id")]
    public partial ItemKind Kind(long id);

    [NullcoQuery("SELECT token FROM value_rows WHERE id = @id")]
    public partial Guid Token(long id);

    [NullcoQuery("SELECT data FROM value_rows WHERE id = @id")]
    public partial byte[]? Data(long id);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (SELECT id FROM value_rows WHERE data = @data) AND id IN (@ids)")]
    public partial ValueTask<IReadOnlyList<long>> ByData(byte[] data, params long[] ids);
}

[NullcoDialect("SqlServer")]
public partial class SqlServerValueRowRepository(DbConnection connection) : IValueRowQueries
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("INSERT INTO value_rows (id, held, clock, moment, qty, big, small, kind, token, data, note) VALUES (@id, @held, @clock, @moment, @qty, @big, @small, @kind, @token, @data, @note)")]
    public partial int Insert(ValueRow row);

    [NullcoQuery("UPDATE value_rows SET note = @note WHERE id = @id")]
    public partial int Rename(long id, ValueRow row);

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id")]
    public partial List<ValueRow> All();

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id; -- all")]
    public partial Page<ValueRow> Paged(int pageSize, int pageIndex);

    [NullcoQuery("SELECT id FROM value_rows WHERE held = @held AND clock = @clock")]
    public partial List<long> ByDate(DateOnly held, TimeOnly clock);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (@ids)")]
    public partial List<long> ByIds(IReadOnlyList<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE id NOT IN (@ids) ORDER BY id")]
    public partial List<long> ExceptIds(IEnumerable<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE note IN (@notes)")]
    public partial List<long> ByNotes(IReadOnlyList<string> notes);

    [NullcoQuery("SELECT id FROM value_rows WHERE held IN (@dates)")]
    public partial List<long> ByDates(IReadOnlyList<DateOnly> dates);

    [NullcoQuery("SELECT id FROM value_rows WHERE token IN (@tokens)")]
    public partial List<long> ByTokens(IReadOnlyList<Guid> tokens);

    [NullcoQuery("SELECT id FROM value_rows WHERE kind IN (@kinds)")]
    public partial List<long> ByKinds(IReadOnlyList<ItemKind> kinds);

    [NullcoQuery("SELECT id FROM value_rows WHERE (@held IS NULL OR held = @held) AND (@note IS NULL OR note = @note) AND (@kind IS NULL OR kind = @kind) ORDER BY id")]
    public partial List<long> Search(DateOnly? held, string? note, ItemKind? kind);

    [NullcoQuery("SELECT held FROM value_rows WHERE id = @id")]
    public partial DateOnly? Held(long id);

    [NullcoQuery("SELECT clock FROM value_rows WHERE id = @id")]
    public partial TimeOnly Clock(long id);

    [NullcoQuery("SELECT moment FROM value_rows WHERE id = @id")]
    public partial DateTimeOffset Moment(long id);

    [NullcoQuery("SELECT kind FROM value_rows WHERE id = @id")]
    public partial ItemKind Kind(long id);

    [NullcoQuery("SELECT token FROM value_rows WHERE id = @id")]
    public partial Guid Token(long id);

    [NullcoQuery("SELECT data FROM value_rows WHERE id = @id")]
    public partial byte[]? Data(long id);

    [NullcoQuery("DECLARE @wanted varbinary(max) = @data; SELECT id FROM value_rows WHERE id IN (SELECT id FROM value_rows WHERE data = @wanted) AND id IN (@ids)")]
    public partial ValueTask<IReadOnlyList<long>> ByData(byte[] data, params long[] ids);
}
