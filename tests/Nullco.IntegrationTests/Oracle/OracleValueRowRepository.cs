using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading.Tasks;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Aggregates;

namespace Nullco.IntegrationTests.Oracle;

[NullcoDialect("Oracle")]
public partial class OracleValueRowRepository(DbConnection connection) : IValueRowQueries
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("INSERT INTO value_rows (id, held, clock, moment, qty, big, small, kind, token, data, note) VALUES (:id, :held, :clock, :moment, :qty, :big, :small, :kind, :token, :data, :note)")]
    public partial int Insert(ValueRow row);

    [NullcoQuery("UPDATE value_rows SET note = :note WHERE id = :id")]
    public partial int Rename(long id, ValueRow row);

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id")]
    public partial List<ValueRow> All();

    [NullcoQuery("SELECT id, held, clock, moment, qty, big, small, kind, token, data, note FROM value_rows ORDER BY id; -- all")]
    public partial Page<ValueRow> Paged(int pageSize, int pageIndex);

    [NullcoQuery("SELECT id FROM value_rows WHERE held = :held AND clock = :clock")]
    public partial List<long> ByDate(DateOnly held, TimeOnly clock);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (:ids)")]
    public partial List<long> ByIds(IReadOnlyList<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE id NOT IN (:ids) ORDER BY id")]
    public partial List<long> ExceptIds(IEnumerable<long>? ids);

    [NullcoQuery("SELECT id FROM value_rows WHERE note IN (:notes)")]
    public partial List<long> ByNotes(IReadOnlyList<string> notes);

    [NullcoQuery("SELECT id FROM value_rows WHERE held IN (:dates)")]
    public partial List<long> ByDates(IReadOnlyList<DateOnly> dates);

    [NullcoQuery("SELECT id FROM value_rows WHERE token IN (:tokens)")]
    public partial List<long> ByTokens(IReadOnlyList<Guid> tokens);

    [NullcoQuery("SELECT id FROM value_rows WHERE kind IN (:kinds)")]
    public partial List<long> ByKinds(IReadOnlyList<ItemKind> kinds);

    [NullcoQuery("SELECT id FROM value_rows WHERE (:held IS NULL OR held = :held) AND (:note IS NULL OR note = :note) AND (:kind IS NULL OR kind = :kind) ORDER BY id")]
    public partial List<long> Search(DateOnly? held, string? note, ItemKind? kind);

    [NullcoQuery("SELECT held FROM value_rows WHERE id = :id")]
    public partial DateOnly? Held(long id);

    [NullcoQuery("SELECT clock FROM value_rows WHERE id = :id")]
    public partial TimeOnly Clock(long id);

    [NullcoQuery("SELECT moment FROM value_rows WHERE id = :id")]
    public partial DateTimeOffset Moment(long id);

    [NullcoQuery("SELECT kind FROM value_rows WHERE id = :id")]
    public partial ItemKind Kind(long id);

    [NullcoQuery("SELECT token FROM value_rows WHERE id = :id")]
    public partial Guid Token(long id);

    [NullcoQuery("SELECT data FROM value_rows WHERE id = :id")]
    public partial byte[]? Data(long id);

    [NullcoQuery("SELECT id FROM value_rows WHERE id IN (SELECT id FROM value_rows WHERE DBMS_LOB.COMPARE(data, :data) = 0) AND id IN (:ids)")]
    public partial ValueTask<IReadOnlyList<long>> ByData(byte[] data, params long[] ids);
}
