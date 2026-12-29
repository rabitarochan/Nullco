# Nullco

Nullco は、 **SQL ファースト** な C# 用 ORM です。 ランタイムで動的にクエリを組み立てる代わりに、 Roslyn Source Generator が `partial` メソッドの本体を **コンパイル時に展開** します。 結果として、 リフレクションも式木コンパイルも不要な、 ADO.NET にきわめて近い実行コードが得られます。

実行時のオーバーヘッドが最小限であるだけでなく、 SQL は属性として手元に残り続けます。 `INSERT` や `SELECT` を「あとから差し替える」発想ではなく、 「SQL がコードのとなりにある」状態を維持できる点が、 他の ORM とは大きく異なる特徴です。

Nullco は SQLite / PostgreSQL / SQL Server / MySQL / Oracle といった主要 RDBMS に対応しています。 さらに、 `NullcoDialect` MSBuild プロパティを切り替えることで、 同一の attribute から方言固有の SQL を emit できます。 OpenTelemetry / ILogger / Metrics の組み込み計装も標準でサポートし、 production-grade な運用に必要な観測性を最初から備えています。

開発体験の面では、 Roslyn Analyzer / CodeFix が `partial` 漏れや SQL パラメータの不整合をビルド時に検出し、 IDE 上から自動修正を提案します。

## リンク

- [Getting Started](getting-started.md) - 最小構成で動かす
- [Aggregates](aggregates.md) - Spring Data JDBC と同じ考え方で集約を保存する
- [SQL の中の C# の式](expressions.md) - 値と条件に C# の式を書く
- [Transactions](transactions.md) - 属性を付けたメソッドを transaction の中で実行する
- [API Reference](api/) - 型・属性・API 一覧
- リポジトリ: <https://github.com/rabitarochan/Nullco>
