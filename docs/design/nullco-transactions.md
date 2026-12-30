# Nullco.Transactions 設計

使い方は [docs/site/transactions.md](../site/transactions.md) を参照。

| # | 決定 | 理由 |
|---|---|---|
| T-1 | Nullco と別のパッケージにし、 互いに依存しない。 接点は標準の `DbConnection` だけにする | Dapper だけを使うコードでも使える。 Nullco は `BeginTransaction()` を呼ぶだけで外側に参加するため、 変更が要らない |
| T-2 | `RunAsync` に処理を渡す形を基本にし、 属性は付けない | 書いた場所で始まり、 同じ class の中から呼んでも、 一部だけでも、 書いたとおりに動く。 属性は、 効かない呼び出し方か、 1 つの処理を 2 つのメソッドに分ける手間のどちらかが残る |
| T-3 | 進行中の transaction は `DbTransactionManager` の instance が持つ。 `AsyncLocal` は使わない | どの transaction に入るかが、 渡した connection だけで決まる |
| T-4 | connection だけでなく command も包む | 包んだ transaction を引数で渡すコード (Dapper の `transaction:`) が、 driver の command への代入で失敗する |
| T-5 | command は、 作った時点ではなく実行する時点の transaction に入る | transaction の外で作った command や、 `RequiresNew` をまたいで使う command が、 黙って別の transaction に入らない |
| T-6 | rollback だけにする印は、 savepoint ごとに持つ | `Nested` の中で参加した処理が失敗しても、 savepoint まで戻せば外側は commit できる |
| T-7 | commit には `CancellationToken` を渡さない | 途中でやめると、 確定したかどうか分からない |
| T-8 | transaction のために開いた connection は、 終わったら閉じる | request の残りの間、 pool の connection を占有しない |
| T-9 | `RunAsync` は、 渡された処理の前後の `await` に `ConfigureAwait(false)` を付けない | 付けると、 処理が呼び出し元と違う context で始まる |
| T-10 | rollback の失敗は投げず、 connection を閉じる | 元の例外を隠さない。 閉じれば DB が rollback する |
| T-11 | 同期の `Run` に非同期の処理を渡したら例外にする | 処理が終わる前に commit してしまう |
| T-12 | `RequiresNew` と `Nested` には、 名前付きの `RunInNewTransactionAsync` と `RunNestedAsync` を用意する。 `RunAsync` の `Propagation` も残す | `RunAsync` では `Propagation` が処理の後ろに来て、 処理が長いと見落とす。 `Mandatory` や実行時の切り替えには引数が要る |
| T-13 | 参加した処理が失敗したら、 その transaction では SQL も実行させない | MySQL の deadlock のように DB が先に rollback していると、 続きの SQL が transaction の外で確定する |
| T-14 | transaction の途中の open は無視する。 connection が切れていたら例外にする | 自分で open と close をするコードも参加できる。 開き直すと、 続きの SQL が transaction の外で確定する |

## 次の段階

- メソッドに付ける属性。 interface の実装を生成する試作が `feat/transactional-attribute` ブランチにある
- commit の後に実行する処理の登録 (`OnCommitted`)、 OpenTelemetry の計測、 読み取り専用と timeout
