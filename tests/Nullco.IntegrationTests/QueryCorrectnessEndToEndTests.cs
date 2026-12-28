using System.Data.Common;
using Microsoft.Data.Sqlite;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests;

public enum LongCode : long { Small = 1, Large = 5_000_000_000 }

public abstract class ShelfItemBase
{
    public long Id { get; set; }

    public virtual string Title { get; set; } = "";
}

public sealed class ShelfItem : ShelfItemBase
{
    public override string Title { get; set; } = "";

    public LongCode Code { get; set; }

    public string Label => Title + Id;
}

public record ShelfKey(long Id);

public sealed record ShelfRow(long Id, string Title) : ShelfKey(Id)
{
    public LongCode Code { get; set; }

    [NullcoTransient]
    public string? Note { get; set; }

    public List<string> Labels { get; set; } = [];
}

public sealed record Pair(string A, string B);

public sealed record Doubled(long Id, long Twice);

/// <summary>SQLite の列に小文字の TEXT で保存する値。</summary>
public sealed record Slug(string Value);

public sealed class SlugHandler : INullcoTypeHandler<Slug>
{
    public System.Data.DbType TargetDbType => System.Data.DbType.String;

    public void Set(DbParameter parameter, Slug value) => parameter.Value = value.Value.ToLowerInvariant();

    public Slug Get(DbDataReader reader, int ordinal) => new(reader.GetString(ordinal));
}

[NullcoDialect("Sqlite")]
public partial class ShelfRepository(DbConnection connection)
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("INSERT INTO shelf (title, code) VALUES (@title, 1); SELECT last_insert_rowid()")]
    public partial long InsertAndGetId(string title);

    [NullcoQuery("INSERT INTO shelf (title, code) SELECT title, code FROM shelf")]
    public partial int CopyAll();

    [NullcoQuery("INSERT INTO shelf (title, code) VALUES (@Title, @Code)")]
    public partial int Insert(ShelfItem item);

    [NullcoQuery("SELECT * FROM shelf WHERE id = @id")]
    public partial ShelfItem? FindItem(long id);

    [NullcoQuery("SELECT id, title, code FROM shelf WHERE id = @id")]
    public partial ShelfRow? FindRow(long id);

    [NullcoQuery("SELECT id, title, code FROM shelf WHERE id = @id")]
    public partial ShelfItem GetItem(long id);

    [NullcoQuery("SELECT id, title, code FROM shelf WHERE id = @id")]
    public partial Task<ShelfItem> GetItemAsync(long id);

    [NullcoQuery("SELECT COUNT(*) FROM shelf WHERE code IN (@codes)")]
    public partial long CountByCodes(IReadOnlyList<LongCode> codes);

    [NullcoQuery("SELECT COUNT(*) FROM shelf WHERE title IN (@slugs)")]
    public partial long CountBySlugs(IReadOnlyList<Slug> slugs);

    [NullcoQuery("SELECT COUNT(*) FROM tokens WHERE token IN (@tokens)")]
    public partial long CountTokens(IReadOnlyList<Guid> tokens);

    [NullcoQuery("SELECT COUNT(*) FROM tokens WHERE token IN (@tokens)")]
    public partial long CountOptionalTokens(IEnumerable<Guid?> tokens);

    [NullcoQuery("INSERT INTO tokens VALUES (@token)")]
    public partial int InsertToken(Guid token);

    [NullcoQuery("SELECT * FROM x UNION ALL SELECT * FROM y")]
    public partial List<Pair> FindPairs();

    [NullcoQuery("SELECT *, id * 2 AS twice FROM shelf ORDER BY id")]
    public partial List<Doubled> FindDoubled();

    [NullcoQuery("SELECT price FROM (SELECT 1 AS id, 0.00001 AS price UNION SELECT 2, NULL) ORDER BY id")]
    public partial List<decimal?> FindPrices();

    [NullcoQuery("SELECT time('03:04:05')")]
    public partial TimeOnly GetClock();

    [NullcoQuery("SELECT title FROM shelf ORDER BY id")]
    public partial Task<List<string>> FindTitlesAsync();

    [NullcoQuery("SELECT code FROM shelf ORDER BY id")]
    public partial IAsyncEnumerable<LongCode> StreamCodes();

    [NullcoQuery("SELECT id FROM shelf ORDER BY id")]
    public partial Page<long> PageOfIds(int pageSize, int pageIndex);

    [NullcoQuery("SELECT code FROM shelf WHERE id = @id")]
    public partial Task<LongCode?> FindCodeAsync(long id);

    [NullcoQuery("SELECT COUNT(*) FROM shelf WHERE title = 'a' {{if ids != null}} AND id IN (@ids) {{/if}}")]
    public partial long CountIn(IReadOnlyList<long>? ids);
}

[NullcoTable("baskets")]
public sealed class Basket
{
    [NullcoId] public long Id { get; set; }

    public HashSet<BasketItem> Items { get; } = [];

    public HashSet<BasketGift> Gifts { get; } = [];
}

[NullcoTable("basket_items")]
public sealed record BasketItem(string Name)
{
    [NullcoId] public long Id { get; set; }
}

[NullcoTable("basket_gifts")]
public sealed record BasketGift(string Name);

[NullcoDialect("Sqlite")]
public partial class BasketRepository(DbConnection connection) : ICrudRepository<Basket, long>
{
    private readonly DbConnection _connection = connection;
}

/// <summary>書いたとおりの行と値が得られることを SQLite で確認する。</summary>
public class QueryCorrectnessEndToEndTests
{
    private static ShelfRepository Open()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE shelf (code INTEGER NOT NULL, title TEXT NOT NULL, id INTEGER PRIMARY KEY AUTOINCREMENT);
            CREATE TABLE tokens (token TEXT);
            CREATE TABLE x (b TEXT, a TEXT);
            CREATE TABLE y (b TEXT, a TEXT);
            INSERT INTO shelf (title, code) VALUES ('a', 1), ('b', 5000000000);
            INSERT INTO x VALUES ('b1', 'a1');
            INSERT INTO y VALUES ('b2', 'a2');
            """;
        command.ExecuteNonQuery();
        return new ShelfRepository(connection);
    }

    [Fact]
    public void Id_selected_after_an_insert_is_returned()
    {
        var shelf = Open();
        Assert.Equal(3, shelf.InsertAndGetId("c"));
        Assert.Equal(4, shelf.InsertAndGetId("d"));
        Assert.Equal(4, shelf.CopyAll());
    }

    [Fact]
    public void Inherited_properties_are_read_and_written()
    {
        var shelf = Open();
        Assert.Equal((2, "b", LongCode.Large), shelf.FindItem(2) is { } item ? (item.Id, item.Title, item.Code) : default);

        shelf.Insert(new ShelfItem { Title = "c", Code = LongCode.Large });

        Assert.Equal(("c", LongCode.Large), shelf.FindItem(3) is { } added ? (added.Title, added.Code) : default);
    }

    [Fact]
    public void Properties_in_the_body_of_a_record_are_read()
    {
        var row = Open().FindRow(2);
        Assert.Equal((2, "b", LongCode.Large, null), (row!.Id, row.Title, row.Code, row.Note));
        Assert.Empty(row.Labels);
    }

    [Fact]
    public async Task Missing_row_throws_when_the_return_type_is_not_nullable()
    {
        var shelf = Open();
        Assert.Null(shelf.FindItem(9));
        Assert.Contains("GetItem", Assert.Throws<InvalidOperationException>(() => shelf.GetItem(9)).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => shelf.GetItemAsync(9));
        Assert.Equal("a", (await shelf.GetItemAsync(1)).Title);
    }

    [Fact]
    public void Values_in_a_list_are_converted_like_single_values()
    {
        var shelf = Open();
        var token = Guid.NewGuid();
        shelf.InsertToken(token);
        Assert.Equal(1, shelf.CountTokens([token, Guid.NewGuid()]));
        Assert.Equal(1, shelf.CountOptionalTokens([null, token]));
        Assert.Equal(1, shelf.CountByCodes([LongCode.Large]));
        Assert.Equal(2, shelf.CountBySlugs([new Slug("A"), new Slug("B")]));
    }

    [Fact]
    public void Star_keeps_the_columns_of_every_select()
    {
        var shelf = Open();
        Assert.Equal([new Pair("a1", "b1"), new Pair("a2", "b2")], shelf.FindPairs());
        Assert.Equal([new Doubled(1, 2), new Doubled(2, 4)], shelf.FindDoubled());
    }

    [Fact]
    public async Task Single_columns_are_read_as_values()
    {
        var shelf = Open();
        Assert.Equal([0.00001m, null], shelf.FindPrices());
        Assert.Equal(new TimeOnly(3, 4, 5), shelf.GetClock());
        Assert.Equal(["a", "b"], await shelf.FindTitlesAsync());
        var codes = new List<LongCode>();
        await foreach (var code in shelf.StreamCodes()) codes.Add(code);
        Assert.Equal([LongCode.Small, LongCode.Large], codes);
        Assert.Equal([2], shelf.PageOfIds(1, 1).Items);
        Assert.Equal(LongCode.Large, await shelf.FindCodeAsync(2));
        Assert.Null(await shelf.FindCodeAsync(9));
    }

    [Fact]
    public void Optional_list_condition_is_skipped_only_for_null()
    {
        var shelf = Open();
        Assert.Equal(1, shelf.CountIn(null));
        Assert.Equal(0, shelf.CountIn([]));
        Assert.Equal(1, shelf.CountIn([1, 2]));
    }

    [Fact]
    public void Set_still_finds_its_records_after_ids_are_assigned()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE baskets (id INTEGER PRIMARY KEY AUTOINCREMENT);
            CREATE TABLE basket_items (id INTEGER PRIMARY KEY AUTOINCREMENT, baskets INTEGER NOT NULL, name TEXT NOT NULL);
            CREATE TABLE basket_gifts (baskets INTEGER NOT NULL, name TEXT NOT NULL CHECK (name <> 'bad'));
            """;
        command.ExecuteNonQuery();
        var baskets = new BasketRepository(connection);
        var apple = new BasketItem("apple");
        var basket = new Basket { Items = { apple, new BasketItem("pear") } };

        baskets.Save(basket);

        Assert.NotEqual(0, apple.Id);
        Assert.Contains(apple, (IReadOnlySet<BasketItem>)basket.Items);

        // 失敗して ID が元に戻った後も見つかる
        var plum = new BasketItem("plum");
        var failing = new Basket { Items = { plum }, Gifts = { new BasketGift("bad") } };
        Assert.ThrowsAny<DbException>(() => baskets.Save(failing));
        Assert.Equal(0, plum.Id);
        Assert.Contains(plum, (IReadOnlySet<BasketItem>)failing.Items);
    }
}
