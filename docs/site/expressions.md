# SQL の中の C# の式

`[NullcoQuery]` の SQL には、 `@(…)` の形で C# の式を書けます。 Spring Data の SpEL (`:#{…}`) にあたる機能ですが、 専用の式言語はありません。 式はビルド時に型まで検査され、 値は必ず SQL の parameter として渡されます。

```csharp
using System;
using System.Collections.Generic;
using System.Data.Common;
using Nullco;

public partial class OrderRepository(DbConnection connection, ICurrentUser currentUser, TimeProvider clock)
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("""
        SELECT id, customer FROM orders
        WHERE owner_id = @(currentUser.Id)
          AND created_at >= @(clock.GetUtcNow().AddDays(-days))
        """)]
    public partial List<OrderRow> FindMyRecent(int days);
}
```

生成されるコードでは、 SQL は定数のままです。 式の値は変数に入れてから parameter に渡します。

```csharp
var currentUserId = currentUser.Id;
var expr1 = clock.GetUtcNow().AddDays(-days);
using var cmd = _connection.CreateCommand();
cmd.CommandText = """
    SELECT id, customer FROM orders
    WHERE owner_id = @currentUserId
      AND created_at >= @expr1
    """;
```

`@(…)` は値を渡す書き方です。 文字列を SQL にそのまま埋め込む `{@name}` とは違い、 式の結果が SQL の一部になることはありません。

## 式の規則

| 項目 | 規則 |
|---|---|
| 使える名前 | メソッドの引数、 repository のメンバー (private と primary constructor の引数も含む)、 その file の `using` で見える型と拡張メソッド |
| 使える式 | プロパティ、 メソッド呼び出し、 計算、 `?.`、 `??`、 `?:` など、 値を返す C# の式 |
| 使えない式 | 代入、 `++` / `--`、 `await` |
| 結果の型 | メソッドの引数と同じ。 enum、 `Guid`、 `INullcoTypeHandler<T>` の変換も同じように働く |
| `null` | DB の `NULL` として渡す |
| `IN` 句 | `IN (@(filter.Ids))` のようにコレクションを返す式を書くと、 要素ごとの parameter に展開する |
| 評価の回数 | 1 回の呼び出しで 1 回。 同じ式を 2 か所に書いても 1 つの parameter になる。 `Page<T>` の件数と行の SQL でも同じ値を使う |
| parameter 名 | `currentUser.Id` のような単純な式は `currentUserId`、 それ以外は `expr1` から番号を振る |

parameter の記号が `:` の Oracle でも、 式は `@(…)` と書きます。

## 条件によって SQL を変える

`{{if 条件}} … {{else}} … {{/if}}` の条件にも、 `bool` を返す C# の式を書けます。

```csharp
public sealed record OrderFilter(string? Customer = null, IReadOnlyList<long>? Ids = null);

[NullcoQuery("""
    SELECT id, customer FROM orders
    WHERE owner_id = @(currentUser.Id)
    {{if !string.IsNullOrEmpty(filter.Customer)}} AND customer = @(filter.Customer.Trim()) {{/if}}
    {{if filter.Ids is { Count: > 0 }}} AND id IN (@(filter.Ids)) {{/if}}
    ORDER BY id
    """)]
public partial List<OrderRow> Search(OrderFilter filter);
```

`{{if}}` の中の値は、 条件が成り立つときだけ評価します。 上の例では、 `Customer` が `null` のときに `Trim()` は呼ばれません。 `{{if}}` を入れ子にすることはできません。

## 間違いはビルドエラーになる

式に誤りがあると NLC024 になります。 エラーは SQL の中のその式の位置に出ます。

| 誤り | 例 |
|---|---|
| 名前が見つからない | `@(user.Nme)` |
| C# として正しくない、 括弧が閉じていない | `@(id + )` |
| 使えない式 | `@(id = 3)` |
| parameter にできない型 | `@(filter)` |

## テーブル名を共有する

テーブル名は parameter にできないため、 `@(…)` ではなく C# の定数を使います。

```csharp
public static class Tables { public const string Orders = "orders"; }

[NullcoQuery($"SELECT id, customer FROM {Tables.Orders} WHERE id = @id")]
public partial OrderRow? Find(long id);
```

補間文字列の中で `{{if}}` を使うときは、 C# の規則に従って波括弧を重ねる必要があります。

## 制約

- 使えるのは `[NullcoQuery]` だけです。 `.sql` ファイル、 ストアドプロシージャ、 メソッド名から作るクエリには書けません
- PostgreSQL の `@` は絶対値の演算子でもあります。 `@(x)` は式として読まれるため、 絶対値は `abs(x)` か `@ (x)` と書いてください
- 他の source generator が作るメンバーは使えません
- `text?.Unquote()` のように、 `?.` に続けて拡張メソッドを呼ぶことはできません
- 式は文字列の中にあるため、 IDE の補完と名前の一括変更は効きません。 古い名前が残ると NLC024 で気づけます。 複雑な計算は、 repository のメソッドにしてから呼ぶと読みやすくなります
