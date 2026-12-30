# Transactions

`Nullco.Transactions` は、 処理を transaction の中で実行するための小さな library です。 `DbTransaction` を引数で渡さなくても、 Nullco の repository、 Dapper、 手書きの `DbCommand` が同じ transaction に入ります。

Nullco とは独立したパッケージです。 Dapper だけを使うプロジェクトでも使えます。

## 準備

```bash
dotnet add package Nullco.Transactions --prerelease
```

`DbTransactionManager` を、 request などの処理単位ごとに 1 つ作ります。 repository や Dapper を使う class には、 その `Connection` を渡します。

```csharp
services.AddScoped(_ => new DbTransactionManager(() => new NpgsqlConnection(connectionString)));
services.AddScoped<DbConnection>(sp => sp.GetRequiredService<DbTransactionManager>().Connection);
```

## 使い方

```csharp
using Nullco.Transactions;

public class OrderService(DbTransactionManager transactions, OrderRepository orders, AuditDao audit)
{
    public Task<long> PlaceAsync(Order order) => transactions.RunAsync(async () =>
    {
        var saved = await orders.SaveAsync(order); // Nullco
        await audit.WriteAsync("placed");          // Dapper: connection.ExecuteAsync(...)
        return saved.Id;
    });
}
```

例外なく終われば commit し、 例外が出れば rollback します。 進行中の transaction があれば参加するため、 `RunAsync` の中から `RunAsync` を使うメソッドを呼んでも、 1 つの transaction になります。 同期版は `Run` です。

`RunAsync` は、 ユースケースの入口であるアプリケーションサービスで使うのがおすすめです。 そこから呼ぶドメインサービスと repository は、 transaction を意識する必要がありません。

## 一部だけ動きを変える

別の transaction で実行するには `RunInNewTransactionAsync` を使います。

```csharp
public Task PlaceAsync(Order order) => transactions.RunAsync(async () =>
{
    // 注文が rollback しても、 進めた番号は戻らない
    order.Number = await transactions.RunInNewTransactionAsync(() => numbers.NextAsync());
    await orders.SaveAsync(order);
});
```

| メソッド | `Propagation` | 進行中の transaction がある | 無い |
|---|---|---|---|
| `RunAsync` | `Required` (既定) | 参加する | 開始する |
| `RunInNewTransactionAsync` | `RequiresNew` | 別の connection で開始する | 開始する |
| `RunNestedAsync` | `Nested` | savepoint を作り、 失敗したらそこまで戻す | 開始する |
| | `Mandatory` | 参加する | 例外になる |

- 同期版は `RunInNewTransaction` と `RunNested` です
- `RunAsync` と `BeginAsync` には `Propagation` を渡せます。 `Mandatory` を使うときや、 実行時に切り替えるときに使います
- `isolationLevel` で分離レベルを指定できます。 進行中の transaction と違うレベルを指定して参加すると、 例外になります
- `RunInNewTransactionAsync` は connection を同時に 2 本使います。 pool の大きさに注意してください。 SQLite は書き込む transaction を 1 つしか持てないため、 進行中の transaction の中では使えません
- `RunNestedAsync` と `Nested` は .NET 8 以降で使えます

## 例外を catch して続ける

参加した `RunAsync` が失敗すると、 呼び出し側が例外を `catch` しても、 SQL を続けることも commit することもできません。 `TransactionRolledBackException` になります。 途中まで書いた変更を、 気付かずに commit しないためです。

失敗した分だけ戻して続けるには `RunNestedAsync` を使います。

```csharp
try { await transactions.RunNestedAsync(() => PlaceAsync(order)); }
catch (OutOfStockException) { }
```

一意制約違反など、 SQL のエラーを `catch` して続けるときも、 その SQL を `RunNestedAsync` で囲んでください。 囲まないと、 PostgreSQL では `RunAsync` が例外なく終わっても、 何も保存されません。 エラーが起きた transaction の commit を、 PostgreSQL が rollback に変えるためです。

## 範囲を自分で決める

`BeginAsync` を使うと、 commit する条件とタイミングを自分で書けます。 `CommitAsync` を呼ばずに抜けると rollback します。

```csharp
await using var transaction = await transactions.BeginAsync();
await orders.SaveAsync(order);
var result = await payments.RequestAsync(order);
await transaction.CommitAsync();
if (result.IsPending) throw new PaymentPendingException(); // 注文は残る
```

`Connection.BeginTransaction()` と `NullcoTransaction.BeginAsync(connection)` もそのまま使え、 進行中の transaction があれば参加します。 ただし、 外側を `NullcoTransaction` で始めたときは、 その中で `RunNestedAsync` と `RunInNewTransactionAsync` を使わないでください。 repository の失敗が外側の失敗として記録され、 途中まで書いた変更が commit されることがあります。 外側も `RunAsync` か `BeginAsync` で始めてください。

## request 全体を transaction にする

ASP.NET Core の middleware で始めます。 response を送り始める直前に commit するため、 commit に失敗したときに成功の response を返しません。

```csharp
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method))
    {
        await next(context);
        return;
    }
    var transactions = context.RequestServices.GetRequiredService<DbTransactionManager>();
    await using var transaction = await transactions.BeginAsync(cancellationToken: context.RequestAborted);
    context.Response.OnStarting(async () =>
    {
        if (context.Response.StatusCode < 400) await transaction.CommitAsync();
    });
    await next(context);
    await context.Response.StartAsync(); // 本文が無い response でも commit する
});
```

例外を response に変える middleware (`UseExceptionHandler` など) は、 この middleware より前に登録してください。

response を送り始めた後に実行する SQL (streaming など) は、 この transaction に入りません。

## 注意

- **別の connection を使う処理は参加しません。** 別の DI scope の処理や、 自分で `new NpgsqlConnection()` する処理や、 `Func<DbConnection>` を受け取る repository が当たります。 ビルド時には検出できません
- **`Connection` は driver の型ではありません。** `COPY` など driver 固有の機能には `transactions.Connection.Inner` を使います。 `NpgsqlBatch` などの `DbBatch` も、 `Inner` から作ります
- **Dapper で PostgreSQL の配列を渡せません。** `= ANY(@ids)` に `int[]` を渡すと失敗します。 Dapper が、 connection の型の名前で PostgreSQL を見分けるためです。 `IN @ids` と書くか、 配列の `TypeHandler` を登録してください
- **1 つの `DbTransactionManager` を、 複数の処理から同時に使えません。** `Task.WhenAll` で SQL を並べて実行しないでください
- **`await` を忘れないでください。** 内側の処理が終わる前に外側が commit しようとすると、 例外になります
- Nullco の domain event は、 これまでと同じく各操作の直後に発行されます。 commit の後ではありません
- 分散 transaction と EF Core との連携には対応していません

## Spring との違い

- `RunAsync` は `TransactionTemplate` にあたります。 `@Transactional` にあたる属性はありません
- すべての例外で rollback します。 Spring の `@Transactional` の既定では、 検査例外では rollback しません
- 参加するときの分離レベルの違いを、 無視せずに例外にします
- `Supports`、 `NotSupported`、 `Never`、 `readOnly`、 `timeout` はありません
