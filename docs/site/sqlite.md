# SQLite の日時と decimal

SQLite には日時と decimal の型がありません。 Nullco は、 どちらも値を失わないように文字列で渡します。 そのため、 列の宣言や SQL の書き方によっては、 比較の結果が見た目と変わります。

## 日時

`DateTime` は `2026-01-02T03:04:05.0000000Z` のような ISO 8601 の形で保存します。 一方、 SQLite の `CURRENT_TIMESTAMP` と `datetime()` は `2026-01-02 03:04:05` を返します。 日付と時刻の間の文字が違うため、 この 2 つを文字列のまま比べると、 同じ日の値の大小が逆になることがあります。

列の既定値や条件には、 Nullco と同じ形の値を使ってください。

```sql
CREATE TABLE posts (
    id INTEGER PRIMARY KEY,
    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now'))
);
```

すでに `CURRENT_TIMESTAMP` で保存した列と比べるときは、 両方を `julianday()` に通します。

```sql
SELECT id FROM posts WHERE julianday(created_at) >= julianday(@since)
```

## decimal

`TEXT` と宣言した列に decimal を保存すると、 大小の比較は文字列の比較になります。 `'9'` は `'10'` より大きいと判定されます。

decimal の列は `NUMERIC` か `DECIMAL(10, 2)` と宣言してください。 SQLite が数値として比較します。

```sql
CREATE TABLE products (id INTEGER PRIMARY KEY, price NUMERIC NOT NULL);
```

すでに `TEXT` で宣言した列では、 SQL の中で変換します。

```sql
SELECT id FROM products WHERE CAST(price AS NUMERIC) > CAST(@price AS NUMERIC)
```
