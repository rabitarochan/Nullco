# Transactions

`Nullco.Transactions` は、 Spring の `@Transactional` にあたる機能です。 メソッドに `[NullcoTransactional]` を付けると、 transaction の開始、 commit、 rollback をするコードをビルド時に生成します。

Nullco とは独立したパッケージです。 Nullco の repository、 Dapper、 手書きの `DbCommand` を、 同じ transaction で使えます。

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

`partial` メソッドに属性を付け、 本体は `Core` を加えた名前のメソッドに書きます。 `PlaceAsync` の本体は `PlaceCoreAsync`、 `Place` の本体は `PlaceCore` です。

```csharp
using Nullco.Transactions;

public partial class OrderService(DbTransactionManager transactions, OrderRepository orders, AuditDao audit)
{
    [NullcoTransactional]
    public partial Task PlaceAsync(Order order, CancellationToken cancellationToken);

    private async Task PlaceCoreAsync(Order order, CancellationToken cancellationToken)
    {
        await orders.SaveAsync(order, cancellationToken); // Nullco
        await audit.WriteAsync("placed");                 // Dapper: connection.ExecuteAsync(...)
    }
}
```

例外なく終われば commit し、 例外が出れば rollback します。 普通のメソッドに属性を付けると NLT001 になり、 IDE のコード修正で 2 つに分けられます。

実行時の proxy を使わないため、 同じ class の中から呼んでも transaction が効きます。

## 設定

| プロパティ | 意味 |
|---|---|
| `Propagation` | 既に transaction があるときの振る舞い (次の表) |
| `IsolationLevel` | 開始する transaction の分離レベル。 進行中の transaction と違うレベルを指定して参加すると、 例外になる |
| `NoRollbackFor` | commit してから投げ直す例外の型。 派生型も含む |
| `On` | 使う `DbTransactionManager` の名前。 class に複数あるときに `On = nameof(_reporting)` のように書く |

| `Propagation` | 進行中の transaction がある | 無い |
|---|---|---|
| `Required` (既定) | 参加する | 開始する |
| `RequiresNew` | 別の connection で開始する | 開始する |
| `Nested` | savepoint を作り、 失敗したらそこまで戻す | 開始する |
| `Mandatory` | 参加する | 例外になる |

- 参加した処理が失敗すると、 呼び出し側が例外を握りつぶしても commit できません。 `TransactionRolledBackException` になります。 失敗しても続けたい処理には `Nested` を使います
- `RequiresNew` は connection を同時に 2 本使います。 pool の大きさに注意してください。 SQLite は書き込む transaction を 1 つしか持てないため、 `RequiresNew` は使えません
- `Nested` は .NET 8 以降で使えます

## 属性を使わない書き方

```csharp
await using var transaction = await transactions.BeginAsync();
await orders.SaveAsync(order);
await transaction.CommitAsync(); // 呼ばずに抜けると rollback
```

`Connection.BeginTransaction()` と `NullcoTransaction.BeginAsync(connection)` もそのまま使え、 進行中の transaction があれば参加します。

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
| NLT001 | `partial` メソッドでないか、 本体がある |
| NLT002 | 本体のメソッドが無いか、 引数か戻り値が合わない |
| NLT003 | 使う `DbTransactionManager` を決められない |
| NLT004 | `IAsyncEnumerable<T>`、 `yield`、 `async void` など、 メソッドが戻っても処理が終わっていない |
| NLT005 | 本体のメソッドを直接呼んでいる (警告)。 transaction が始まらない |
| NLT006 | `NoRollbackFor` に例外でない型がある |

## Spring との違い

- すべての例外で rollback します。 Spring の既定では、 検査例外では rollback しません
- 参加するときの分離レベルの違いを、 無視せずに例外にします
- `Supports`、 `NotSupported`、 `Never`、 `readOnly`、 `timeout` はありません
