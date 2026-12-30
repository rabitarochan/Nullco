# 集約リポジトリ

Spring Data JDBC と同じ考え方で、 集約 (aggregate) を SQL を書かずに保存・取得します。 `partial class` に契約 interface を宣言すると、 Source Generator が実装を生成します。 リフレクションは使いません。

```csharp
using System.Data.Common;
using Nullco;
using Nullco.Abstractions;

[NullcoTable("orders")]
public class Order
{
    public long Id { get; set; }
    public string Customer { get; set; } = "";
    [NullcoVersion] public int? Version { get; set; }
    [NullcoEmbedded(Prefix = "ship_")] public Address ShipTo { get; set; } = new("", "");
    public List<OrderLine> Lines { get; set; } = new();
}

public sealed record Address(string Street, string City);

[NullcoTable("order_lines")]
public sealed record OrderLine(string Sku, int Quantity);

public interface IOrderRepository : IAsyncPagingAndSortingRepository<Order, long>
{
    Task<IReadOnlyList<Order>> FindByShipToCityOrderByIdDescAsync(string city, CancellationToken cancellationToken = default);
}

public partial class OrderRepository(DbConnection connection) : IOrderRepository
{
    private readonly DbConnection _connection = connection;
}
```

```sql
CREATE TABLE orders (
    id INTEGER PRIMARY KEY AUTOINCREMENT, customer TEXT NOT NULL, version INTEGER NOT NULL,
    ship_street TEXT NOT NULL, ship_city TEXT NOT NULL);
CREATE TABLE order_lines (
    orders INTEGER NOT NULL REFERENCES orders (id), orders_key INTEGER NOT NULL,
    sku TEXT NOT NULL, quantity INTEGER NOT NULL);
```

動く例は `sandbox/NullcoGeneratorSandbox` にあります。

## 契約 interface

| 同期 | 非同期 | 内容 |
|---|---|---|
| `ICrudRepository<T, TId>` | `IAsyncCrudRepository<T, TId>` | Save / Find / Exists / Count / Delete |
| `IPagingAndSortingRepository<T, TId>` | `IAsyncPagingAndSortingRepository<T, TId>` | 上記と `FindAll(Sort)`、 `FindAll(PageRequest)` |
| `IQueryByExampleRepository<T>` | `IAsyncQueryByExampleRepository<T>` | `Example<T>` による検索 |

`Save` は、 `IPersistable.IsNew`、 version、 ID の順に見て、 新規なら INSERT、 そうでなければ UPDATE します。 version は `int?` なら `null`、 `int` なら `0` が新規です。 version が無ければ、 ID が既定値 (`0`、 `null` など) のときに新規とみなします。

**`Save` の戻り値を使ってください。** record など immutable な型では、 採番された ID を持つ新しいインスタンスが返ります。

UPDATE では、 子の行をいったん削除して入れ直します。 子テーブルを集約の外から参照しないでください。

## Mapping

| 属性 | 意味 |
|---|---|
| `[NullcoTable("name", Schema = "s")]`、 `[NullcoColumn("name")]` | テーブル名と列名。 省略時は命名規則 (`NullcoNamingConvention`) で変換 |
| `[NullcoId]` | 主キー。 省略時は `Id` という名前のプロパティ |
| `[NullcoSequence("name")]` | ID を sequence から採番 (PostgreSQL / SQL Server / Oracle) |
| `[NullcoVersion]` | 楽観ロック。 競合時は `OptimisticLockingException` |
| `[NullcoEmbedded(Prefix = "p_")]` | 値オブジェクトを親の列に展開。 `[NullcoId]` と併用すると複合キー |
| `[NullcoMappedCollection(IdColumn = "...", KeyColumn = "...")]` | 子テーブルの列名を指定 |
| `[NullcoTransient]`、 `[NullcoReadOnly]`、 `[NullcoInsertOnly]` | 保存しない、 読むだけ、 INSERT 時だけ書く |
| `[NullcoCreatedDate]`、 `[NullcoLastModifiedDate]`、 `[NullcoCreatedBy]`、 `[NullcoLastModifiedBy]` | 監査 (集約ルートのみ) |
| `[NullcoPersistenceConstructor]` | 読み込みに使う constructor |

関連は型で決まります。

| プロパティの型 | 関連 | 子テーブルに必要な列 (親が `orders`) |
|---|---|---|
| class / record | 1-1 | `orders` |
| `HashSet<T>`、 `ICollection<T>` など | 順序なしの 1-n | `orders` |
| `List<T>`、 `T[]` など | 順序つきの 1-n | `orders`、 `orders_key` (0 からの番号) |
| `Dictionary<TKey, T>` など | key つきの 1-n | `orders`、 `orders_key` (key) |

子も自分の子を持てます。 子に ID が無い場合、 孫テーブルは親の列をすべて引き継ぎます (例: `orders`、 `orders_key`、 `order_lines_key`)。 複合キーの親は `親テーブル名_列名` で参照します。

別の集約は `AggregateReference<Customer, int>` で ID だけを持ちます。 n-n は、 参照を 1 つ持つ子の `HashSet` で表します。

## 参照先をまとめて読む

`AggregateReference` の参照先は自動では読み込みません。 一覧の要素ごとに `FindById` を呼ぶと、 要素の数だけ SQL が実行されます (N+1)。 `FindReferencedAsync` は、 参照先を重複なしでまとめて読みます。

```csharp
// Order.Customer の型は AggregateReference<Customer, int>
var orders = await orderRepository.FindAllAsync();
var customers = await customerRepository.FindReferencedAsync(orders, o => o.Customer);
foreach (var order in orders)
{
    if (customers.TryGetValue(order.Customer, out var customer)) Console.WriteLine(customer.Name);
}
```

参照先が存在しない場合、 辞書に含まれません。 ID の一覧から辞書を作るには `FindMapByIdAsync(ids)` を使います。 どちらも 400 件ごとに 1 回の SQL で読みます。 同期版は `FindReferenced` と `FindMapById` です。

`foreach` や `Select` の中で、 要素から取り出した ID を `FindById` に渡すと、 ビルド時に NLC022 で警告します。

## 複数件の保存と削除

`SaveAll`、 `InsertAll`、 `DeleteAllById` などは、 次の単位で SQL をまとめます。

| 対象 | まとめ方 |
|---|---|
| 子の INSERT | 1 文に複数行 (parameter 400 個まで) |
| 子の DELETE、 version の無いルートの DELETE | 400 件ごとに 1 文 |
| ID を DB が採番する行の INSERT、 ルートの UPDATE、 version のあるルートの DELETE | 1 件ずつ |

`Save` で 1 件だけを保存するときも、 子はまとめて INSERT します。

保存前の callback と event は書き込みの前に、 保存後の callback と event はまとめた書き込みがすべて終わってから、 渡した順に呼びます。 削除も同じです。

## メソッド名クエリ

契約 interface を拡張した自分の interface か、 class の `partial` メソッドに宣言します。

- 動詞: `Find` / `Get` / `Read` / `Query` / `Search` / `Stream`、 `Count`、 `Exists`、 `Delete` / `Remove`
- 述語: `And`、 `Or`、 `Between`、 `LessThan(Equal)`、 `GreaterThan(Equal)`、 `Before`、 `After`、 `IsNull`、 `IsNotNull`、 `Like`、 `StartingWith`、 `EndingWith`、 `Containing`、 `Not`、 `In`、 `NotIn`、 `True`、 `False`、 `IgnoreCase`、 `AllIgnoreCase`
- 修飾: `Distinct`、 `First` / `Top<n>`、 `OrderBy...Asc/Desc`
- 引数: 値は並び順で述語に対応します。 `Sort`、 `PageRequest`、 `Limit`、 `CancellationToken` はどこに置いても構いません
- 戻り値: 集約、 `List<T>` など、 配列、 `Page<T>`、 `Slice<T>`、 `IAsyncEnumerable<T>`、 列の一部だけを持つ DTO や interface ([必要な項目だけを読む](#必要な項目だけを読む))

等価比較の引数が `null` なら `IS NULL` になります。 解釈できない名前はビルド時に NLC013 になります。

複雑な条件は、 生成される private プロパティ `Aggregates` で書けます。

```csharp
public Task<List<Order>> SearchAsync(string? customer, string city)
{
    var criteria = Criteria.Where("ShipTo.City").Is(city);
    if (customer is not null) criteria = criteria.And(Criteria.Where("Customer").StartsWith(customer));
    return Aggregates.FindListAsync(AggregateQuery.Where(criteria).OrderBy(Sort.By("Id")).Take(50));
}
```

`[NullcoQuery]` も同じ class に書けます。 集約を返すメソッドでは、 子の行も読み込まれます。

```csharp
[NullcoQuery("SELECT * FROM orders WHERE customer = @customer")]
public partial Task<List<Order>> FindRawAsync(string customer);
```

`Sort` と `Criteria` のプロパティ名は mapping と照合され、 一致しなければ例外になります。 SQL に文字列として埋め込まれることはなく、 値はすべて parameter で渡します。

- `Distinct` は DTO や interface を返すときに意味を持ちます。 並べ替えに使えるのは返す型に含まれる列だけで、 行ロックとは併用できません
- `In` の要素は 1 つずつ parameter になります。 SQL Server の上限は 1 文あたり 2100 個です。 ID での取得には、 自動で分割する `FindAllById` を使ってください
- SQLite と dialect 未指定のとき、 行ロックの指定は無視されます
- `LIKE` 系の大文字と小文字の区別は、 DB の照合順序に従います

## 必要な項目だけを読む

戻り値を DTO や interface にすると、 その型にある項目の列だけを SELECT します。 interface を実装する class は、 SQL と一緒にコンパイル時に生成されます。

```csharp
public interface IOrderView
{
    long Id { get; }
    string Customer { get; }
    ICityView ShipTo { get; }              // 埋め込みは入れ子の型で読める
    string Label => $"{Id}: {Customer}";   // 実装のあるメンバーは列にならない

    public interface ICityView { string City { get; } }
}

public sealed record OrderDestination(long Id, Address ShipTo);

public interface IOrderRepository : IAsyncCrudRepository<Order, long>
{
    Task<List<IOrderView>> FindViewsByCustomerAsync(string customer);   // SELECT id, customer, ship_city
    Task<List<OrderDestination>> FindAllDestinationsAsync();            // SELECT id, ship_street, ship_city
}
```

迷ったら record を使ってください。 テストデータを `new` で作れます。 interface は、 `IHasCustomer` のような小さな interface を継承して項目を使い回すときや、 読み取り専用の形だけを公開したいときに向いています。

- プロパティは、 名前と型が集約と一致する必要があります。 埋め込みの項目は、 `ShipToCity` のような平らな名前でも読めます
- interface に書けるのは、 getter だけのプロパティと、 実装のあるメンバーです。 `set` や `init`、 実装のないメソッドがあると NLC013 になります
- 集約で null になりうる埋め込みは、 `ICityView? BillTo` のように `?` を付けます。 null かどうかを集約と同じ基準で決めるため、 このときは埋め込みの全列を読みます
- 子テーブルは読めません。 必要なときは集約を返してください
- 集約が実装している interface を返す場合も、 集約ではなく、 必要な列だけを読んだ別の object になります
- 実装つきのメンバーは C# の機能のため、 .NET Core 3.0 以降で使えます

`[NullcoQuery]` も interface を返せます。 この場合は入れ子にできません。 列名は DTO と同じ規則で対応し、 実装できない interface は NLC023 になります。

```csharp
public interface ICustomerTotal { string Customer { get; } long Orders { get; } }

[NullcoQuery("SELECT customer, COUNT(*) AS orders FROM orders GROUP BY customer")]
public partial Task<List<ICustomerTotal>> CountByCustomerAsync();
```

## 実行される SQL を確認する

SQL はコンパイル時に決まり、 生成コードに書かれた文字列がそのまま実行されます。 IDE で `{class 名}.Aggregate.g.cs` を開くか、 次の設定でファイルに出力して確認します。

```xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)Generated</CompilerGeneratedFilesOutputPath>
</PropertyGroup>
```

保存・読込・削除の SQL は、 `__NullcoSql` の中にテーブルごとの定数として並びます。

```csharp
/// <summary>Lines (OrderLine)</summary>
public static class Child_Lines
{
    public const string Insert = """
        INSERT INTO "order_lines" ("sku", "quantity", "orders", "orders_key")
        VALUES (@sku, @quantity, @parentId, @key)
        """;
```

メソッド名から作る query は、 メソッドの中に SQL の全文があります。

```csharp
public async Task<List<Order>> FindByCustomerAsync(string customer)
{
    const string sql = """
        SELECT "id", "customer", "version"
        FROM "orders"
        WHERE "customer" = @customer
        """;
```

実行時に SQL へ足されるのは、 引数で決まる次の部分だけです。

- `Sort` / `PageRequest` / `Limit` の並び順と件数
- 複数行の INSERT の行の繰り返し
- IN 句の parameter の並びと、 `null` を渡せる引数の `IS NULL`
- `Criteria`、 `Example`、 `LockMode` を `Aggregates` に渡したときの条件と lock

独自の命名規則 (`Custom:`) では、 列名の部分だけを起動後に 1 度変換します。

### `ORDER BY {@orderBy}` の列チェック

`[NullcoQuery]` の `{@orderBy}` は文字列をそのまま SQL に埋め込みます。 対応する列が無いときは、 次の 2 か所で警告します。

| いつ | 対象 | 警告 |
|---|---|---|
| ビルド時 | 引数が定数の呼び出し (条件演算子、 `??`、 switch 式の分岐も含む) | NLC021 |
| 実行時 | `[NullcoLogger]` を付けた class のすべての呼び出し | logger に Warning。 列名以外の式も対象 |

戻り値の型の列と、 SQL に書かれている名前 (別名や JOIN 先の列) を対応する列とみなします。 型に無い列をテーブルの列として並べ替えに使う場合も警告になるため、 不要なら NLC021 を抑制してください。

次の場合は警告しません。

- `*` と JOIN を併用した SQL
- 戻り値が entity でないメソッド
- 独自の命名規則 (ビルド時は常に、 実行時は集約以外の戻り値)
- 実装が別のプロジェクトにある interface 経由の呼び出し (ビルド時のみ)

警告が出ても SQL は変更されず、 そのまま実行されます。 外部の入力で並べ替える場合は、 `Sort` を使ってください。 一致しないプロパティ名は例外になります。

## Transaction

集約 1 つの保存は、 それ自体が 1 つの transaction です。 複数の操作をまとめるには `NullcoTransaction` を使います。 同じ connection を使う repository と `[NullcoQuery]` メソッドは、 自動で参加します。

```csharp
await using var transaction = await NullcoTransaction.BeginAsync(connection);
await orders.SaveAsync(order);
await stocks.SaveAsync(stock);
transaction.Commit(); // 呼ばずに抜けると rollback
```

既存の `DbTransaction` は `NullcoTransaction.Use(transaction)` で渡します。 この場合、 保存に失敗したら必ず自分で rollback してください。 例外を無視して commit すると、 途中まで書き込まれた集約が残ります。 `Func<DbConnection>` を使う repository は操作ごとに別の connection を開くため、 参加しません。

`DbTransaction` を渡さずに Dapper と同じ transaction で使う場合や、 savepoint と独立した transaction が必要な場合は、 [Nullco.Transactions](transactions.md) を使います。

## 監査、 callback、 event

repository に `AggregateContext` 型の field かプロパティがあれば、 それを使います。 無ければ `AggregateContext.Default` です。

```csharp
var context = new AggregateContext { CurrentAuditor = () => currentUser.Name };
context.AddCallback(new NormalizeCustomer());           // IBeforeConvertCallback<Order> など
context.EventPublished += e => log.Add(e);              // BeforeSaveEvent<T>、 AfterSaveEvent<T> など
context.DomainEventPublished += e => bus.Publish(e);    // IHasDomainEvents を実装した集約の event
```

domain event は、 保存の書き込みが確定してから発行します。 `NullcoTransaction` の中では、 各操作の直後です。

## Oracle での注意

- テーブル名と列名は `"` で囲んで出力するため、 大文字と小文字が区別されます。 `"` なしで作ったテーブルは大文字になるので、 `NullcoNamingConvention` を `UPPER_SNAKE_CASE` にするか、 `[NullcoTable("ORDERS")]` のように指定してください
- 型は `Guid` が `RAW(16)`、 `bool` が `NUMBER(1)`、 `DateOnly` が `DATE`、 `TimeOnly` が `INTERVAL DAY TO SECOND` に対応します
- 空文字は NULL として保存されます (Oracle の仕様)
- `[NullcoQuery]` の parameter は `:name` と書きます。 値は名前で対応するため、 引数の順序は SQL と違っていても構いません
- `[NullcoStoredProcedure]` の引数は、 procedure の定義と同じ順に並べてください。 ODP.NET が並び順で対応させます
- `DbCommand` を包む接続 (計測用の wrapper など) が ODP.NET の `BindByName` を公開していない場合は、 `[NullcoQuery]` も並び順での対応になります

## Spring Data JDBC との違い

| Spring Data JDBC | Nullco |
|---|---|
| interface だけで proxy が作られる | interface を実装する `partial class` を 1 つ書く |
| enum は文字列で保存 | 整数で保存 |
| `@Modifying` | 不要。 SQL の種類から判断 |
| `@Transactional` | `NullcoTransaction` |
| `@Column` を constructor なしの private field に適用 | setter、 init、 または constructor 引数が必要 (無ければ NLC020) |
| converter (`JdbcCustomConversions`) | `INullcoTypeHandler<T>` |
| SpEL (`:#{…}`) | `[NullcoQuery]` に C# の式を `@(…)` で書く ([SQL の中の C# の式](expressions.md)) |
| `@Value` を使う open projection | interface に実装つきのプロパティを書く |
| `Class<T>` を渡す dynamic projection | 戻り値の型ごとにメソッドを分ける |
| 子テーブルの projection、 MyBatis 連携、 Liquibase の changeset 生成 | 対応しない |

埋め込みオブジェクトの中に関連は置けません。 repository class は generic や入れ子にできません。
