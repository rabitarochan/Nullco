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

当初計画 (実装着手時に CTO 判断で全件 v3 へ送り、 v2.4 は Low 指摘の cleanup に充当):

- ~~H-4 `BeginTransactionAsync` スコープ API~~ → v3 (WebAPI で DI/引数渡しで代替するため不採用)
- ~~H-6 (本格) `SqlServerDialect` / `PostgreSqlDialect`~~ → v3 (H-5 satellite と同時着地予定)
- ~~H-5 satellite NuGet 分離~~ → v3

v2.4 で実際に実施した **柔軽な仕上げ** (4 件、 Low 指摘 cleanup):

- `namingKind` dead path 引数削除 (`QueryMethodParser.Parse` / `ParameterBinder.Bind`)
- `SqlTokenizer` の keyword に `FROM` / `ORDER` / `BY` / `LIMIT` / `OFFSET` 追加 + `SelectProjectionAnalyzer.IsSelectListTerminator` を `Kind` 比較化
- `ReaderMappingEmitter.cs` の日本語コメント 4 箇所を英訳 (ファイル内スタイル統一)
- `RepositoryCandidate` 新設で `IsCandidateForGenerator` / `IsCandidateForDerivation` の重複統一

### v3 以降に持ち越し

- H-1 残り (Stored Proc)
- H-3 残り (動的 WHERE `{{if}}`)
- H-4 (BeginTransactionAsync、 需要が出れば再評価)
- H-5 satellite NuGet
- H-6 本実装 (SqlServerDialect / PostgreSqlDialect)
- H-7 `INullcoTypeHandler<T>`
- H-9 [NullcoGenerateInterface] (v2.2 着手時に CTO 判断で不採用)
- H-10, H-11, H-12, H-13, H-15, H-16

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

実装着手時の CTO 判断結果を [x] で併記:

- [x] **NULL012 の扱い**: **v2 では保留** (descriptor のみ温存、 emit ロジック未実装)。 v3 で deprecate or 再定義を `AnalyzerReleases.Unshipped.md` に明記して確定する
- [x] **`NullcoNamingConvention` の Custom 拡張**: **v2 では `Custom:Namespace.Type` 不採用** (snake_case / preserve / camelCase / PascalCase / UPPER_SNAKE_CASE の 5 種に絞る)。 v3 で H-5 satellite と連動して再評価
- [x] **`Page<T>` の API 形**: **独立 record** `Page<T>(IReadOnlyList<T> Items, int TotalCount, int? PageSize, int? PageIndex)` に確定。 OFFSET/FETCH は `Dialect.FormatLimit` 経由で自動付与
- [x] **`[NullcoGenerateInterface]` の挙動**: **不採用** (v2.2 着手時にユーザー判断、 partial class + 手書き interface で十分)
- [x] **satellite NuGet**: **v3 へ** (H-6 本実装と同時着地)
- [x] **Auto-SELECT の SQL 文法**: **`SELECT *` を Generator が拾って展開** に確定 (省略形 `FROM users WHERE ...` は不採用)。 手書き列リスト (`SELECT id, name FROM users`) は尊重して展開しない
- [x] **Query Derivation のメソッド名語彙**: **中位セット** に確定 → 動詞 `Find` / `Get` / `Count` / `Delete` + `Top<N>` / `First`、 述語 `By<Prop>(And/Or<Prop>)*` (等価のみ、 `Between` / `Like` / `In` / `IsNull` / `Not` は v3)、 並び `OrderBy<Prop>(Asc|Desc)?`
- [x] **Auto-SELECT × Query Derivation × 手書き SQL の優先順位**: **手書き `[NullcoQuery]` > Query Derivation > 完全自動 (`SELECT *` 展開)** に確定。 `[NullcoQuery]` または `[NullcoQueryFile]` が付いた瞬間 Query Derivation はオフ

加えて v2 着手中に発生した CTO 判断:

- [x] **enum マッピング**: **int (INTEGER 保存) デフォルト**。 `INullcoTypeHandler<T>` 機構は v3 で
- [x] **Guid / DateTimeOffset 保存型**: **string (Sqlite では TEXT、 Guid="D" / DateTimeOffset="O")**。 SqlServer/PostgreSql は v3 で Native (uniqueidentifier / datetimeoffset / uuid / timestamptz) に切替予定
- [x] **`NullcoConfigureAwait` デフォルト**: **false (= `.ConfigureAwait(false)` を付与)** ← ライブラリ層定石
- [x] **`{@name}` 構造的 placeholder**: 動的 ORDER BY / identifier 用に採用。 値は parameterize しない (ユーザー責任、 将来 NULL017 で whitelist 警告余地)
- [x] **`[NullcoQueryFile]` ファイル未発見の挙動**: 既存 NULL009 (SQL must not be empty) で代用、 専用 NULL016 は v3 候補

---

## F. 推奨される最初の 1 PR (v2 着手時)

ロードマップ消化を始める最初の commit としては、 **A-4 (dead enum 値削除) + A-1 (SQL トークナイザ最小版)** が小さく独立しており、 後段の作業の足場となるので適切。 TDD で実施する。

---

## G. v2 完了サマリ (2026-05 時点)

### 達成
- v2.0〜v2.4 計 14 サブ項目中 **11 実装、 3 を CTO 判断で v3 へ送り**
- テスト **212 → 489 (+277)**、 dotnet build **0 warnings 維持**
- 16 commits (この v2 セッション中)

### v2 で導入した新規語彙 (設計書本文に未記載分)
- `[NullcoQueryFile("path.sql")]` — AdditionalFiles 経由 SQL 読み込み
- `{@name}` — 構造的 SQL 断片 (動的 ORDER BY / identifier)
- `Page<T>(Items, TotalCount, PageSize?, PageIndex?)` — pagination 標準型
- `pageSize` / `pageIndex` (case-insensitive、 snake/camel 両対応) — Page<T> マジック引数
- Query Derivation 動詞: `Find` / `Get` / `Count` / `Delete` (+ `Top<N>` / `First` / `By<P>(And|Or<P>)*` / `OrderBy<P>(Asc|Desc)?`)
- `NullcoConfigureAwait` MSBuild プロパティ
- `NullcoTransactionScope` (v3 H-4 で採用予定、 v2 ではまだ配布せず)
- `TypeMapping(DbType, TypeStorageKind)` — Dialect が宣言、 Reader/Param 両側で 4-storage (Native / TextStored / IntegerStored / BlobStored) 戦略

### v2 で実装した Diagnostic
- **NULL008 真実装** (SelectProjectionAnalyzer 経由) — Error
- **NULL013 QueryDerivationFailed** 新規追加 — Warning (AnalyzerReleases.Shipped.md 記載済)

### v3 持ち越し負債 (リスク評価付き)

| 項目 | リスク | 対応案 |
|---|---|---|
| **enum underlying narrowing** (`(T)GetInt32` 固定) | Medium: long / byte / short underlying enum で overflow/narrow 例外 | H-7 (INullcoTypeHandler) と統合、 または TypeMapping に EnumUnderlying を持たせ Reader を出し分け |
| **NULL013 と CS8795 の二重発生** | Low: warning + partial method 未実装 error が同時表示 | NULL013 を error 昇格、 または失敗時に diagnostic-only stub method を emit |
| **NULL012 未再定義** | Low (docs): descriptor のみ存在、 emit 条件不在 | AnalyzerReleases.Unshipped.md に deprecate or 再定義の方針を記載 |
| **SqlTokenizer 多重走査** | Low: ホットパス外、 性能影響限定的 | TokenizeOnce + 各 helper を IEnumerator 共有に再構成 |
| **Page<T> × subquery wrap の ORDER BY 抜き出し** | Medium-Low: 大規模クエリで COUNT 内に余分な ORDER BY を含む | SqlTokenizer に「末尾 ORDER BY 検出」を加えて抜き出し |
| **TypeMapping.DbType を enum 化** | Low: 現状 string DbType 名、 型安全性低い | v3 で SqlServer/PostgreSql 本実装と一体で判断 |
| **`FormatLimit` の dialect 拡張** | Low: SqlServer の `OFFSET ... ROWS FETCH NEXT ... ROWS ONLY` 等 | v3 H-6 実装時に `FormatLimitClause(limitExpr, offsetExpr)` 追加 |
| **`SplitPredicates` LongestMatchFirst** | Low: derivation の predicate 拡張時にトークン境界事故の可能性 | 述語拡張時に Trie 化 |
| **char 空文字時の `IndexOutOfRangeException`** | Low: edge case | TypeMapping の char に nullable-or-default 戦略 |

### v3 推奨スコープ (CTO 提案、 別ドキュメント `nullco-v3.md` で起こす予定)

**v3.0 Must (前提インフラ)**
- H-13 netstandard2.0 / net48 polyfill — `IAsyncEnumerable` polyfill、 .NET Framework 案件への到達
- H-12 `Nullco.Abstractions` 分離 — `Page<T>` を消費者プロジェクトに公開する軽量 abstractions
- H-7 `INullcoTypeHandler<T>` — enum narrowing と TextStored 拡張 (CSV / JSON 列) を一手にカバー

**v3.1 Database Reach**
- H-6 本実装 (SqlServerDialect / PostgreSqlDialect)
- H-5 satellite NuGet (`Nullco.Dialect.SqlServer` / `.PostgreSql`)

**v3.2 Query DSL Completion**
- H-3 残 (動的 WHERE `{{if}}`)
- H-1 残 (Stored Procedure)
- Query Derivation 拡張 (Between/Like/In/IsNull/Exists/Update + multi-key OrderBy + Page<T> × Derivation)

**v3.3 Operations**
- H-11 OpenTelemetry / `ILogger`
- H-10 名前付き接続 / `Func<DbConnection>`
- H-15 Testcontainers / BenchmarkDotNet
- H-16 DocFX / `dotnet new` template / Roslyn CodeFix

**v3.4 Polish**
- H-4 `BeginTransactionAsync` (DI で代替可能と判断済だが、 ユーザー要望が出れば AsyncLocal 設計を再評価)

### v1 → v2 の質的変化サマリ

| 観点 | v1 | v2 |
|---|---|---|
| 型対応 | プリミティブ + string のみ | enum / Guid / DateOnly / TimeOnly / DateTimeOffset / decimal / char / byte[] (4-storage 戦略) |
| SQL 解析 | 各所で regex 散乱 | `SqlTokenizer` 集約、 keyword 統一 |
| SELECT 句記述 | 全列を手で書く | `SELECT *` 自動展開 + メソッド名から SELECT 自動生成 |
| WHERE 句記述 | 全条件を SQL で書く | `FindByEmailAndStatus` でメソッド名から自動生成 |
| ページング | 手 SQL + 自前型 | `Page<T>` + COUNT/SELECT 自動分割 + 動的 ORDER BY |
| 接続パイプライン | メソッド数だけ symbol lookup | TypeDecl 単位 1 回 |
| 命名規約 | snake_case ハードコード | 5 種 + Rewriter |
| Diagnostic | 12 件中 10 件発火 | 13 件中 12 件発火 (NULL008 真実装 + NULL013 追加) |
| Async 制御 | 常に context flow | `NullcoConfigureAwait` で opt-in (default false 化) |

「単純 CRUD は SQL ゼロで動かせる」を限定的に達成 (Find/Get/Count/Delete + 等価述語 + OrderBy + Top/First)。 Sqlite では「実用 ORM 水準」 に到達。 SqlServer/PostgreSql の本実装は v3 待ち。
