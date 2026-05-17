# ADR-001: satellite NuGet 分離と Incremental Source Generator の相性

## Status

**Accepted** (2026-05-17)

## Context

- v2 設計書 G 章で「satellite NuGet 分離 (H-5)」を v3.1 で計画していた。
- v3.1 で SqlServer / PostgreSql / Oracle の 3 dialect を本実装すると、 本体配布サイズが膨張する懸念がある (Sqlite + 3 dialect 同梱)。
- しかし Incremental Source Generator は `Compilation.References` ベースの動的解決と cache 健全性の両立が困難である。 Roslyn 公式ドキュメント (`COMPILATION_REFERENCES` を Incremental Generator で扱う際の注意) でも `MetadataReferencesProvider` 経由の参照集合変更が cache invalidation を粗くすることが warn されている。
- 各 satellite が自前の Generator を持つ「satellite generator」モデルは `Microsoft.CodeAnalysis` 系で前例があるが (e.g. `Microsoft.Extensions.Logging.Generators`)、 本体生成コードとの整合性が複雑になり、 ユーザーが satellite 数だけ Analyzer を有効化する手間が増える。
- 本 ADR は v3.1 H-6 (SqlServerDialect / PostgreSqlDialect / OracleDialect の本実装) と H-5 (satellite NuGet 分離) の方針を v3 全体の配布構成として確定するため、 v3.0 着手前に Accepted する必要がある。

## Considered Alternatives

### A. 各 satellite に自前の Source Generator を持たせる

`Nullco.Dialect.SqlServer.Generator` / `Nullco.Dialect.PostgreSql.Generator` / `Nullco.Dialect.Oracle.Generator` を独立 NuGet として配布し、 各 satellite が自前の Incremental Generator pipeline を持つ。

- **メリット**: 配布サイズ最小、 各 dialect 独立リリースサイクル、 ユーザーは必要な dialect だけ依存
- **デメリット**: 本体生成コードとの整合性が複雑 (生成コード namespace / partial 結合の調停)、 ユーザーが Generator を複数有効化する手間 (`<Analyzer>` を NuGet 数だけ追加)、 各 satellite が generator boilerplate (`IIncrementalGenerator` 実装、 attribute 検出、 emit infrastructure) を持つ

### B. 本体 Generator が `MetadataReferencesProvider` で satellite assembly をスキャン

本体 Generator が 1 個のままで、 `Compilation.References` を走査して satellite (`Nullco.Dialect.SqlServer.dll` 等) を発見、 satellite 内の Dialect 実装をリフレクション (`MetadataReader`) で抽出。

- **メリット**: 配布サイズ削減、 Generator は 1 個でユーザー側の追加作業なし
- **デメリット**: Cache 健全性が assembly 単位で粗くなる (satellite 側の何かが変わるたびに本体 Generator pipeline が無効化)、 Roslyn の `MetadataReader` API でメタデータ抽出が必要 (現状の `ISymbol` ベース transform と paradigm が異なる)、 satellite が source generated コードを持っている場合の取り扱いが複雑

### C. satellite に `[NullcoDialectExtension]` 属性付きクラスをユーザーコード内に強制配置

ユーザーが `[assembly: NullcoDialect("SqlServer")]` 等の boilerplate を自プロジェクトに 1 行書くことで、 satellite を有効化。

- **メリット**: 既存 `ForAttributeWithMetadataName` パターンで発見可能、 cache 健全 (ユーザーコード内 attribute の追加削除のみが trigger)
- **デメリット**: ユーザーが satellite 追加時に `using directive` 以上の手間 (boilerplate コード)、 体験悪化

### D. satellite を分離せず、 本体に全 dialect 同梱

`Nullco` 本体 NuGet パッケージに Sqlite / SqlServer / PostgreSql / Oracle の全 Dialect クラス + TypeMapping table を同梱。

- **メリット**: 配布サイズ悪化のみで設計シンプル、 cache 健全性問題なし、 ユーザーは 1 NuGet を参照するだけ
- **デメリット**: 本体 NuGet パッケージサイズ増 (実測で数 KB レベルと見込み、 致命的ではない)

### E. 本体は dialect 抽象のみ、 「dialect 同梱版」「dialect 別配布版」の 2 種を用意

`Nullco.Full` (全 dialect 同梱) と `Nullco.Core` (dialect 抽象のみ) を並行配布。

- **メリット**: 既存ユーザーへの互換性維持、 ライトユーザーには Core を案内可能
- **デメリット**: メンテ複雑 (2 NuGet を同期リリース)、 ドキュメントが二重化、 satellite 分離の本質問題 (cache 健全性) は Core 側で結局発生

## Decision

**D (satellite を分離せず本体同梱) を v3 では採用** する。

理由:

1. **配布サイズの実測**: SqliteDialect (約 100 行) + 3 dialect (SqlServer / PostgreSql / Oracle) 追加で **数 KB レベル**、 致命的でない。 v3.1 着手時に再計測して許容範囲を確認する運用とする
2. **設計シンプル**: 既存 `DialectRegistry` の switch case に追加するだけ、 cache 健全性問題なし、 Generator pipeline 拡張不要
3. **拡張ポイントは `INullcoTypeHandler<T>`**: ユーザー定義型は v3.0 H-7 で対応、 これは `ForAttributeWithMetadataName` ベースで cache 健全 (D-5 共通スキャナ `MetadataReferenceScanner` 経由)
4. **将来余地**: v4 で「satellite generator」モデル (代替案 A) を再評価。 それまでは「本体同梱 + TypeHandler 拡張」で需要を吸収可能
5. **NuGet 構成の単純化**: v3 では `Nullco` (Generator + 全 dialect) + `Nullco.Abstractions` (runtime) の **2 NuGet 固定** とし、 satellite 命名問題 (`Nullco.Dialect.SqlServer` vs `Nullco.SqlServer`) も同時に消滅させる

## Consequences

- ✅ v3.1 で SqlServer / PostgreSql / Oracle を本体に追加、 Generator pipeline 拡張なし
- ✅ NuGet パッケージは `Nullco` (Generator) + `Nullco.Abstractions` (runtime) の 2 個に固定。 satellite 命名問題が消滅
- ✅ ユーザーは 1 NuGet 参照で全 dialect 利用可能、 オンボーディングコスト最小
- ✅ Generator cache 健全性問題なし (Roslyn ベストプラクティスから逸脱しない)
- ✅ D-5 (`MetadataReferenceScanner` 共通基盤) は `INullcoTypeHandler<T>` / Custom NamingConvention 用途に限定され、 設計が単純化
- ⚠️ 本体パッケージサイズが増加 (許容範囲、 v3.1 着手時に定期計測の運用を開始)
- ⚠️ Dialect の独立リリースサイクルは不可能 (本体リリースに同期)。 ただし v3 段階では 3 dialect の独立リリース需要は想定されない
- ⚠️ v4 で `satellite generator` モデル (代替案 A) を再評価する必要 (Dialect 拡張需要が 4 個目以上に増えた場合、 もしくは特定 dialect の頻繁更新需要が発生した場合)

## References

- [Incremental Generators Cookbook (Roslyn)](https://github.com/dotnet/roslyn/blob/main/docs/features/incremental-generators.cookbook.md) — `MetadataReferencesProvider` 利用時の cache invalidation 注意事項
- [Andrew Lock: Creating an incremental generator](https://andrewlock.net/creating-a-source-generator-part-1-creating-an-incremental-source-generator/) — `Compilation.References` を扱う際の cache 健全性のベストプラクティス
- [Microsoft.Extensions.Logging.Generators](https://github.com/dotnet/runtime/tree/main/src/libraries/Microsoft.Extensions.Logging.Abstractions/gen) — 代替案 A (satellite generator) の前例
- v3 ロードマップ [docs/design/nullco-v3.md](../design/nullco-v3.md) C v3.1 §H-5
- v2 設計書 G 章 (H-5 satellite NuGet 分離の v3 持ち越し方針)
