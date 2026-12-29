# Transactions

`Nullco.Transactions` は、 Spring の `@Transactional` にあたる機能です。 メソッドに `[NullcoTransactional]` を付けると、 transaction の開始、 commit、 rollback をするコードをビルド時に生成します。

Nullco とは独立したパッケージです。 Nullco の repository、 Dapper、 手書きの `DbCommand` を、 同じ transaction で使えます。

## 使い方

```bash
dotnet add package Nullco.Transactions --prerelease
```

interface を実装する class の、 transaction に入れたいメソッドに属性を付けます。

```csharp
using Nullco.Transactions;

public interface IOrderService
{
    Task PlaceAsync(Order order, CancellationToken cancellationToken = default);
    Task<Order?> FindAsync(long id);
}

public class OrderService(OrderRepository orders, AuditDao audit) : IOrderService
{
    [NullcoTransactional]
    public async Task PlaceAsync(Order order, CancellationToken cancellationToken = default)
    {
        await orders.SaveAsync(order, cancellationToken); // Nullco
        await audit.WriteAsync("placed");                 // Dapper: connection.ExecuteAsync(...)
    }

    public Task<Order?> FindAsync(long id) => orders.FindByIdAsync(id); // transaction なし
}
```

例外なく終われば commit し、 例外が出れば rollback します。 進行中の transaction があれば参加します。

生成されるのは、 `OrderService` を包んで `IOrderService` を実装する `OrderServiceTransactional` と、 それを DI に登録するメソッドです。 `DbTransactionManager` は、 request などの処理単位ごとに 1 つ登録します。

```csharp
services.AddScoped(_ => new DbTransactionManager(() => new NpgsqlConnection(connectionString)));
services.AddScoped<DbConnection>(sp => sp.GetRequiredService<DbTransactionManager>().Connection);
services.AddTransactionalOrderService(); // IOrderService を登録する。 lifetime は scoped
```

DI を使わない場合は、 `new OrderServiceTransactional(new OrderService(...), transactions)` と書きます。

### おすすめの付け方

属性は、 ユースケースの入口であるアプリケーションサービスのメソッドに付けます。 そこから呼ぶドメインサービスと repository には付けません。 付けなくても、 同じ scope の `Connection` を使えば同じ transaction に入ります。

## 途中だけ別の transaction にする

`RunAsync` に処理を渡します。 同期版は `Run` です。

```csharp
public class OrderService(DbTransactionManager transactions, IOrderNumbers numbers, OrderRepository orders) : IOrderService
{
    [NullcoTransactional]
    public async Task PlaceAsync(Order order)
    {
        // 注文が rollback しても、 進めた番号は戻らない
        order.Number = await transactions.RunAsync(() => numbers.NextAsync(), Propagation.RequiresNew);
        await orders.SaveAsync(order);
    }
}
```

| `Propagation` | 進行中の transaction がある | 無い |
|---|---|---|
| `Required` (既定) | 参加する | 開始する |
| `RequiresNew` | 別の connection で開始する | 開始する |
| `Nested` | savepoint を作り、 失敗したらそこまで戻す | 開始する |
| `Mandatory` | 参加する | 例外になる |

- 分離レベルも `RunAsync` で指定します。 進行中の transaction と違うレベルを指定して参加すると、 例外になります
- `RequiresNew` は connection を同時に 2 本使います。 pool の大きさに注意してください。 SQLite は書き込む transaction を 1 つしか持てないため、 `RequiresNew` は使えません
- `Nested` は .NET 8 以降で使えます

範囲を自分で書くこともできます。

```csharp
await using var transaction = await transactions.BeginAsync();
await orders.SaveAsync(order);
await transaction.CommitAsync(); // 呼ばずに抜けると rollback
```

`Connection.BeginTransaction()` と `NullcoTransaction.BeginAsync(connection)` もそのまま使え、 進行中の transaction があれば参加します。

## 同じ class の中の呼び出し

属性が効くのは、 interface を通して外から呼んだときだけです。 同じ class の中の呼び出しは、 普通のメソッド呼び出しになります。

```csharp
[NullcoTransactional]
public Task A() => B();      // 外から A を呼ぶと、 ここで始まる
private Task B() => C();     // A の transaction の中で動く
[NullcoTransactional]
public Task C() => ...;      // A の transaction の中で動く

public Task D() => C();      // NLT004: 外から D を呼ぶと、 transaction なしで C が動く
```

`D` のように、 外から呼べるメソッドから transaction なしで属性付きのメソッドに届く場合は、 NLT004 で警告します。 `D` にも属性を付けるか、 `transactions.RunAsync(() => C())` と書いてください。

## 例外を握りつぶすとき

別の class の属性付きメソッドや `RunAsync` の処理が、 参加した transaction の中で失敗すると、 呼び出し側が例外を `catch` しても commit できません。 `TransactionRolledBackException` になります。 途中まで書いた変更を、 気付かずに commit しないためです。

同じ class の中の呼び出しでは、 失敗したことが分からないため、 `catch` すると途中までの変更も commit されます。 どちらの場合も、 失敗した分だけ戻して続けるには `Nested` を使います。

```csharp
try { await transactions.RunAsync(() => PlaceAsync(order), Propagation.Nested); }
catch (OutOfStockException) { }
```

例外を投げても変更を残すには、 `[NullcoTransactional(NoRollbackFor = [typeof(PaymentPendingException)])]` のように例外の型を指定します。 commit してから投げ直します。 派生型も含みます。

## 注意

- **別の connection を使う処理は参加しません。** 自分で `new NpgsqlConnection()` する処理や、 `Func<DbConnection>` を受け取る repository が当たります。 ビルド時には検出できません
- **`Connection` は driver の型ではありません。** `COPY` など driver 固有の機能には `transactions.Connection.Inner` を使います。 `NpgsqlBatch` などの `DbBatch` も、 `Inner` から作ります
- **1 つの `DbTransactionManager` を、 複数の処理から同時に使えません。** `Task.WhenAll` で SQL を並べて実行しないでください
- **`await` を忘れないでください。** 内側の処理が終わる前に外側が commit しようとすると、 例外になります
- Nullco の domain event は、 これまでと同じく各操作の直後に発行されます。 commit の後ではありません
- 分散 transaction と EF Core との連携には対応していません

## 診断

| ID | 内容 |
|---|---|
| NLT001 | class を包めない。 interface を実装していない、 generic、 abstract、 `private` など |
| NLT002 | 属性を付けたメソッドが、 interface のメソッドを実装していない |
| NLT003 | `IAsyncEnumerable<T>`、 `yield`、 `async void` など、 メソッドが戻っても処理が終わっていない |
| NLT004 | 同じ class の中から、 transaction なしで属性付きのメソッドを呼んでいる (警告) |
| NLT005 | 包む前の class を、 DI に登録したり constructor で受け取ったりしている (警告) |
| NLT006 | `NoRollbackFor` に例外でない型がある |

## Spring との違い

- すべての例外で rollback します。 Spring の既定では、 検査例外では rollback しません
- 属性に `propagation` と `isolation` はありません。 同じ class の中から呼ぶと無視されるためです。 `RunAsync` で指定します
- 参加するときの分離レベルの違いを、 無視せずに例外にします
- `Supports`、 `NotSupported`、 `Never`、 `readOnly`、 `timeout` はありません
