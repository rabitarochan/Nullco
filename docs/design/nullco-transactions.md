# Nullco.Transactions 設計

使い方は [docs/site/transactions.md](../site/transactions.md) を参照。

| # | 決定 | 理由 |
|---|---|---|
| T-1 | Nullco と別のパッケージにし、 互いに依存しない。 接点は標準の `DbConnection` だけにする | Dapper だけを使うコードでも使える。 Nullco は `BeginTransaction()` を呼ぶだけで外側に参加するため、 変更が要らない |
| T-2 | 属性はメソッドに付け、 class を包む interface の実装をコンパイル時に生成する | 1 つの処理を 1 つのメソッドで書ける。 当初の `partial` メソッドと `Core` に分ける形は、 書くのが面倒だった。 interceptor は delegate 経由の呼び出しに効かない |
| T-3 | 進行中の transaction は `DbTransactionManager` の instance が持つ。 `AsyncLocal` は使わない | どの transaction に入るかが、 渡した connection だけで決まる |
| T-4 | connection だけでなく command も包む | 包んだ transaction を引数で渡すコード (Dapper の `transaction:`) が、 driver の command への代入で失敗する |
| T-5 | command は、 作った時点ではなく実行する時点の transaction に入る | transaction の外で作った command や、 `RequiresNew` をまたいで使う command が、 黙って別の transaction に入らない |
| T-6 | rollback だけにする印は、 savepoint ごとに持つ | `Nested` の中で参加した処理が失敗しても、 savepoint まで戻せば外側は commit できる |
| T-7 | commit には `CancellationToken` を渡さない | 途中でやめると、 確定したかどうか分からない |
| T-8 | transaction のために開いた connection は、 終わったら閉じる | request の残りの間、 pool の connection を占有しない |
| T-9 | 生成コードに `ConfigureAwait(false)` を付けない | 付けると、 本体が呼び出し元と違う context で始まる |
| T-10 | rollback の失敗は投げず、 connection を閉じる | 元の例外を隠さない。 閉じれば DB が rollback する |
| T-11 | generator は `Nullco.Transactions` に同梱し、 Nullco の generator とは source だけを共有する | 利用者が追加するパッケージが 1 つで済む |
| T-12 | 属性に `Propagation` と `IsolationLevel` を持たせず、 `RunAsync` で指定する | 生成した実装は、 同じ class の中の呼び出しに効かない。 指定が黙って無視される書き方を無くす。 `NoRollbackFor` は、 class の中から呼んでも結果が変わらないため残す |
| T-13 | NLT004 は、 外から呼べる属性なしのメソッドから、 `private` メソッドをたどって属性付きのメソッドに届くときだけ出す | 属性付きのメソッドからしか呼ばれない `private` メソッドは、 必ず transaction の中で動く |
| T-14 | DI への登録は、 class ごとの `AddTransactional{名前}` を生成する。 Microsoft.Extensions.DependencyInjection を参照していなければ生成しない | パッケージの依存を増やさない。 登録し忘れると interface を解決できず、 例外になるので気付ける |

## 次の段階

commit の後に実行する処理の登録 (`OnCommitted`)、 OpenTelemetry の計測、 読み取り専用と timeout。
