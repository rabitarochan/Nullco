# Nullco v2 ロードマップ

## Context

v1 (E-0 〜 E-10、 コミット `f2cc0ab` 〜 `9af0e81`) が完成し、 ADO.NET ベースの最小データアクセスコード生成が動作する状態になった。 v1 の最終ステートは:

- 212 件 green (Unit 206 + Integration 6)、 0 warnings / 0 errors
- 5 属性配布 (`NullcoQuery`, `NullcoConnection`, `NullcoTable`, `NullcoColumn`, `NullcoDialect`)
- 7 種類の return shape 対応 (SingleEntity sync/async, Collection sync/async, IAsyncEnumerable, Scalar, NonQuery/Void/Task)
- POCO パラメータ展開, IN 句展開, CT/Tx 伝搬, partial signature 完全再現
- 全 NULL001-012 Descriptor 集約 (うち 10 件発火実装)
- MSBuild プロパティ `NullcoDialect` / `NullcoNamingConvention` 読み込み
- SQLite in-memory での end-to-end 検証

本ドキュメントは **v2 で取り組むべき項目を優先順位付きで整理** したロードマップ。 v1 設計書 [nullco-v1.md](nullco-v1.md) の **H 章 (Future Work)** に加え、 **v1 実装中に判明した負債** を統合して再評価する。

ステータスは仮置きで、 v2 着手時に再判断する想定。

---

## A. v1 実装中に判明した負債 (v1 設計書には無いもの)

v1 を実装する過程で発見した「v1 で妥協した点」「将来の自分が困りそうな点」。 H 章の項目とは別軸の課題。

### A-1. SQL 解析の脆弱性 — **High**

| 項目 | 現状 | リスク | v2 方針 |
|---|---|---|---|
| `SqlStartsWithSelect` (NonQuery/Scalar 振分) | 正規化後の先頭マッチのみ | CTE (`WITH ... SELECT ...`) / 先頭コメント (`-- ...`) で誤判定 → NonQuery 経路 | 簡易トークナイザに昇格 (コメント・文字列リテラル除去後にトークン解析) |
| `@xx` placeholder 抽出 | 正規表現 `@[A-Za-z_]\w*` | 文字列リテラル内 `'@me'` を誤検出、 PG キャスト `::int` などは現状無視 | 同上、 トークナイザで lexer 化 |
| `IN (@xs)` 検出 (`SqlRewriter`) | upper-case + 正規表現 | 同上、 ネストした括弧や複雑な式に弱い | 同上 |

**着手目安**: 上記 3 つを 1 つの SQL トークナイザに統合する形で 1 PR にまとめる。 関連: `NULL012` の本実装にも必要。

### A-2. Diagnostic の未発火 (v1 で descriptor だけ揃えたもの) — **High**

| ID | 内容 | v1 で未発火の理由 | v2 方針 |
|---|---|---|---|
| NULL008 | Entity column 解決失敗 | v1 は GetOrdinal を実行時に投げる設計のため、 「コンパイル時に解決できなかった列」が定まらない | SQL projection 解析 (A-1 のトークナイザ) で SELECT 句を抜き出し、 EntityShapeAnalyzer の members と突き合わせて差分を NULL008 化 |
| NULL012 | `int` 戻り値 + SELECT 系 SQL の Warning | v1 では `int` + SELECT 開始は ExecuteScalar 経路に分岐するため発火点なし。 設計書の条件が現実と矛盾 | A-1 のトークナイザで「SQL が真に SELECT (= 結果セットを返す) と判定」したうえで、 ユーザーが NonQuery 経路を期待しているケースを別の Warning ID に再定義するか、 NULL012 自体を deprecate |

### A-3. ConnectionResolver の重複呼び出し — **Medium**

| 項目 | 現状 | コスト | v2 方針 |
|---|---|---|---|
| `ConnectionResolver.Resolve` を transform 段階で**メソッド数だけ実行** | E-7 Reviewer 指摘の通り | 結果は同一クラスなら同じ値なので Collect 後の equality でキャッシュは壊れない。 ただし重複計算は無駄 | `SyntaxProvider.CreateSyntaxProvider` で TypeDeclarationSyntax 単位の別 pipeline を作って ConnectionResolution を 1 回だけ算出、 `.Combine` で QueryMethodModel と結合 |

優先度は低い (キャッシュは健全、 ユーザー体感には現状影響なし)。 ただし大規模リポジトリ class でメソッド数が増えると累積する。

### A-4. dead enum 値 — **Low**

`ParameterKind.{CancellationToken, Transaction}` は E-7 で別フィールド管理に移行し、 `QueryMethodModel.Parameters` に詰まらなくなった。 enum 値だけ残っており dead。

v2 方針: enum から削除し `ParameterKind` を `{Scalar, Poco, InClauseCollection}` に絞る。 既存テストの修正が伴う。

### A-5. `[NullcoTable]` が未活用 — **High (v2 の核心の一つ)**

v1 では情報メタデータとして EntityShapeModel に詰めるだけで、 SQL 生成に反映していない。 v2 では以下と連動して活用する:

- **Auto-SELECT** (B-2 新規項目): `SELECT * FROM users` の `users` 部分を `[NullcoTable("user_accounts")]` で上書き、 また FROM 句の補完
- **Query Derivation** (B-2 新規項目): メソッド名から WHERE 句を組み立てるとき、 テーブル名は `[NullcoTable]` を最優先
- **動的 SQL** (H-3): 動的 SELECT/UPDATE で参照
- v1 時点で `EntityShapeModel.TableName` フィールドは用意済みなので、 配線追加だけで活きる

### A-6. `NullcoNamingConvention` MSBuild プロパティの実切替 — **High**

v1 では読み込みのみ、 EntityShapeAnalyzer は規約ハードコード (PascalCase ↔ snake_case)。 v2 では:

| 値 | 振る舞い |
|---|---|
| `snake_case` (default) | 現状動作 |
| `preserve` | プロパティ名をそのまま column 名に |
| `camelCase` / `PascalCase` / `UPPER_SNAKE_CASE` | それぞれの変換器 |
| `Custom:Namespace.TypeName` | 将来: ユーザー定義 IConverter を `MetadataReference` 経由で発見 (H-5 と連動) |

### A-7. テスト基盤の `AnalyzerConfigOptionsProvider` ヘルパ — **Low (整備済み)**

E-10 で `GeneratorTestBase` に globalBuildProperties overload を追加済み。 v2 では `additionalFiles` / per-file options も渡せる完全版に拡張する余地あり (`H-1` の `[NullcoQueryFile]` 実装に必要)。

### A-8. `EnforceExtendedAnalyzerRules` 真対応 — **Low (済)**

E-9 で `AnalyzerReleases.Shipped.md` を導入し RS2008 を解消済み。 残るは `RS1023` (`ImmutableArray` 推奨) などが本実装で出てきたときに対処する程度。

---

## B. v1 設計書 H 章の再評価 (優先順位付き)

v1 設計書 H 章は 16 項目を列挙していたが、 v1 完成後の視点で **v2 で優先するもの** を絞り込む。

### B-1. v2 必須スコープ (= ロードマップ第 1 波)

ユーザーが「v1 で動くは動くが、 v2 で欲しい」と強く感じそうな機能群。

| H 章 | 項目 | 理由 |
|---|---|---|
| **H-8** | enum / `DateOnly` / `TimeOnly` / `Guid` / `DateTimeOffset` マッピング | プリミティブ + string しか動かない現状は実用 ORM として痛い |
| **H-6 (一部)** | `SqliteDialect` の本実装 (型アフィニティ + LIMIT/OFFSET) | sandbox / integration tests が SQLite 前提なので、 ここから着手すれば動作確認が容易 |
| **H-9** | `[NullcoGenerateInterface]` 属性で `IUserRepository` を自動生成 | DI / モックの観点で重要、 既に partial class なので追加だけで実現可能 |
| **A-1, A-2** | SQL トークナイザ + NULL008/012 真実装 | SQL 解析の脆弱性は機能拡張前に潰す方が後段の動的 SQL/Query Derivation で楽 |
| **A-5, A-6** | `[NullcoTable]` 活用 + `NullcoNamingConvention` 実切替 | v1 で配布/読み込みだけ実装した負債を回収 |
| **H-14 (一部)** | `<NullcoConfigureAwait>` MSBuild プロパティで `ConfigureAwait(false)` 切替 | アプリ層では `ConfigureAwait(false)` 不要、 ユーザーから要望が出やすい |

### B-2. v2 推奨スコープ (= ロードマップ第 2 波)

第 1 波の延長線上で「セットで欲しい」もの。

| H 章 | 項目 | 理由 |
|---|---|---|
| **H-1 (一部)** | `[NullcoQueryFile("Queries/FindUser.sql")]` | 長い SQL の保守性向上、 `AdditionalFiles` 経由で読む。 SQL 構文ハイライト/フォーマッタとの相性が良い |
| **H-1 (新規分割)** | **Auto-SELECT** — 戻り値型から SELECT 句生成 | `[NullcoQuery("SELECT * FROM users WHERE id = @id")]` を Generator が `SELECT id, name, email FROM users ...` に展開、 または `[NullcoQuery("FROM users WHERE id = @id")]` のような省略形を許容。 `EntityShapeAnalyzer` と `[NullcoTable]` (A-5) を再利用するため実装コストは中程度。 カラム追加忘れの事故防止に強い |
| **H-1 (新規分割)** | **Query Derivation** — メソッド名から WHERE 句生成 | `partial User? FindByEmail(string email);` で SQL 一切無し動作。 `Find/Get/Count/Delete` + `By<Property>` + `And/Or` + `OrderBy<Property>(Asc\|Desc)` + `Top/First<N>` をサポート対象とする。 メソッド名パーサが独立 DSL になるが、 v2 で踏み込む価値が高い |
| **H-3 (一部)** | 動的 ORDER BY / LIMIT のパラメータ展開 | ページング系で常用。 動的 WHERE (`{{if}}`) よりも単純で先行実装可能。 Query Derivation の `OrderBy` 句と連動 |
| **H-2** | `Page<T>` 型 (Tuple `(IReadOnlyList<T> Items, int TotalCount)` の wrapper) | ページング結果を返す標準パターン。 SQL 側の `OFFSET/FETCH` と組み合わせ |
| **H-4** | `await using var scope = repo.BeginTransactionAsync();` API | 複数メソッド呼び出しを `AsyncLocal<DbTransaction?>` で連結。 v1 の引数受け取り方式と共存 |
| **H-6 (本格)** | `SqlServerDialect` / `PostgreSqlDialect` の本実装 | サテライト分離は H-5 と連動 |

### B-3. v2 任意 / v3 候補 (= ロードマップ第 3 波以降)

実装コストが高いか、 ユーザー層が限定的なもの。

| H 章 | 項目 | 補足 |
|---|---|---|
| H-1 (残) | `[NullcoStoredProcedure]` | 需要次第、 `CommandType.StoredProcedure` + OUT パラメータ対応 |
| H-3 (残) | 動的 WHERE (`{{if condition}}`) | MyBatis 風 DSL 設計が必要、 慎重に。 Query Derivation でカバーできるユースケースを差し引いて再評価する |
| H-5 | satellite NuGet / `[NullcoDialect]` 拡張パターン | H-6 本実装と連動して必要に応じて分離 |
| H-7 | `INullcoTypeHandler<T>` の DI 注入 | コンパイル時拡張で吸収できる範囲が広いので後回し |
| H-8 (残) | JOIN 結果のネスト/結合マッピング | ORM 全体の難所、 v3 候補 |
| H-10 | `Func<DbConnection>` / 名前付き接続 | 需要が出てから |
| H-11 | OpenTelemetry / `ILogger` / Metrics | コードベースが安定してから layer 化 |
| H-12 | `Nullco.Abstractions` 分離 | 実行時ヘルパが増えたら検討 |
| H-13 | `netstandard2.0` / `net48` ターゲット | 需要次第、 `IAsyncEnumerable` polyfill が課題 |
| H-14 (残) | `InternalsVisibleTo`、 OrdinalIndex の事前計算 | パフォーマンス改善、 後段で |
| H-15 | Testcontainers / BenchmarkDotNet | v2 でも段階的に。 まずは SqliteIntegration を拡充 |
| H-16 | DocFX / `dotnet new` template / Roslyn CodeFix | ユーザー導線整備、 v2 終盤 |

---

## C. v2 のスコープ提案 (たたき台)

v2 を **「v1 を実用 ORM 水準に引き上げる minor 弾」** と位置付けるなら、 以下を v2 のスコープに収めるのが現実的:

### v2.0 — Foundation Hardening (= 「v1 の負債を返す」)

- A-1 SQL トークナイザ
- A-2 NULL008 / NULL012 の真実装 (または再定義)
- A-3 ConnectionResolver 重複呼び出し最適化
- A-4 dead enum 値削除
- A-5 `[NullcoTable]` 活用方針確定 (動的 SQL 着手に向けて)
- A-6 `NullcoNamingConvention` 実切替

### v2.1 — Type Coverage & Sqlite Polish

- H-8 enum / DateOnly / TimeOnly / Guid / DateTimeOffset (= 第 1 波)
- H-6 `SqliteDialect` 本実装

### v2.2 — Developer Ergonomics

- H-9 `[NullcoGenerateInterface]`
- H-14 (一部) `<NullcoConfigureAwait>` MSBuild プロパティ

### v2.3 — Query Authoring

- H-1 (一部) `[NullcoQueryFile]`
- **Auto-SELECT** (戻り値型 + `[NullcoTable]` から SELECT 句生成)
- **Query Derivation** (メソッド名から WHERE 句生成、 OrderBy / Top / Count などの動詞語彙を含む)
- H-3 (一部) 動的 ORDER BY / LIMIT
- H-2 `Page<T>`

> v2.3 は **「SQL を書く量を半減させる」** ことを目的とする。 Auto-SELECT + Query Derivation の二段で、 単純な CRUD は SQL 一切無しで動かせる状態を目指す。 ただし「SQL を完全に書かない」をデフォルトにはせず、 ユーザーが `[NullcoQuery("...")]` で明示する形と共存させる。

### v2.4 — Transactions & Other Dialects

- H-4 `BeginTransactionAsync` スコープ API
- H-6 (本格) `SqlServerDialect` / `PostgreSqlDialect`
- 必要に応じて H-5 (satellite NuGet 分離)

### v3 以降に持ち越し

- H-1 残り (Stored Proc, Query Derivation)
- H-3 残り (動的 WHERE)
- H-7, H-8 (残り), H-10, H-11, H-12, H-13

---

## D. 設計原則の継承

v1 で固めた設計原則は v2 でも維持する。

- **G 章 (cache 健全性)**: 中間モデルに `ISymbol` / `SyntaxNode` を含めない、 `EquatableArray<T>` 経由
- **B 章 (pipeline 規律)**: `INamedTypeSymbol` lookup は transform 内、 `Combine(CompilationProvider)` を後段で使わない
- **t-wada 流 TDD**: Red → Green → 三角測量 → Refactor
- **CLAUDE.md**: コメント最小、 不要抽象化禁止、 Conventional Commits (英語)、 dotnet build 0 warnings 維持

新たに v2 で追加する設計原則 (案):

- **D-1**: Diagnostic を新規追加するときは `AnalyzerReleases.Shipped.md` を必ず更新 (E-9 で導入したフォーマット維持)
- **D-2**: SQL トークナイザを 1 箇所に集約し、 ParameterBinder / SqlRewriter / 動的 SQL から共通利用する (現在は各々が独立 regex を持っているので散逸)
- **D-3**: 既存属性の semantics を変更しない (互換維持)。 新機能は新属性または既存属性のオプションパラメータで追加する

---

## E. 未確定事項 (v2 着手前に決める)

- **NULL012 の扱い**: 現状の条件は矛盾。 deprecate するか、 新条件で再定義するか
- **`NullcoNamingConvention` の Custom 拡張**: 文字列ベース DI か、 `MetadataReference` 探索か (H-5 の方針と連動)
- **`Page<T>` の API 形**: tuple か、 独立 record か。 `OFFSET/FETCH` を SQL の中に書かせるか、 メソッドメタデータで指定させるか
- **`[NullcoGenerateInterface]` の挙動**: ユーザー定義 interface があるとき (`: IUserRepository`) と、 無いときの両対応 (自動生成 vs 既存実装) の優先順位
- **satellite NuGet**: `Nullco.Dialect.SqlServer` 等を分離する時期 (v2.4 か、 もっと早いか)
- **Auto-SELECT の SQL 文法**: 省略形 (`FROM users WHERE ...`) を許すか、 `SELECT *` キーワードを Generator が拾って展開する形に統一するか。 ユーザーが手書きで `SELECT id, name FROM users` と明示した場合は **手書きを尊重** (展開しない) という規約は固めておく
- **Query Derivation のメソッド名語彙**: v2 でサポートする動詞 (`Find`/`Get`/`Count`/`Exists`/`Delete`/`First`/`Top<N>` など)、 述語 (`By<Prop>And<Prop>`、 `Between`、 `Like`、 `In`、 `IsNull`、 `Not`)、 並び (`OrderBy<Prop>Asc/Desc`) の範囲を初版で明確化する。 Spring Data 全網羅は v3 以降でも可
- **Auto-SELECT × Query Derivation × 手書き SQL の優先順位**: 同一メソッドで複数が成立しうる場合の解決順は「手書き `[NullcoQuery]` > Query Derivation (メソッド名) > 完全自動」。 ユーザーが `[NullcoQuery]` を付けた瞬間 Query Derivation はオフ、 と明示する

---

## F. 推奨される最初の 1 PR (v2 着手時)

ロードマップ消化を始める最初の commit としては、 **A-4 (dead enum 値削除) + A-1 (SQL トークナイザ最小版)** が小さく独立しており、 後段の作業の足場となるので適切。 TDD で実施する。
