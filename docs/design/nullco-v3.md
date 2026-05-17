# Nullco v3 ロードマップ

## Context

v2 (commit `aa0b970` まで) が完成し、 単純 CRUD は SQL ゼロで動かせる水準に到達した。 v2 の最終ステートは:

- 489 件 green (v1 比 +277)、 dotnet build **0 warnings / 0 errors** 維持
- 4-storage TypeMapping (Native / TextStored / IntegerStored / BlobStored) で enum / Guid / DateOnly / TimeOnly / DateTimeOffset / decimal / char / byte[] をカバー
- `SqlTokenizer` 集約による SQL 解析の一本化、 `SelectProjectionAnalyzer` 経由で NULL008 真実装
- `SELECT *` 自動展開 + Query Derivation (Find/Get/Count/Delete + 等価述語 + OrderBy + Top/First) + `Page<T>` ページング
- `[NullcoQueryFile]` / `{@name}` 構造的 placeholder / `NullcoConfigureAwait` MSBuild プロパティ
- NULL013 (QueryDerivationFailed) 追加で 13 件中 12 件発火

本ドキュメントは **v3 で取り組むべき項目を優先順位付きで整理** したロードマップ。 v2 設計書 [nullco-v2.md](nullco-v2.md) **G 章 (v2 完了サマリ)** で確定した「v3 持ち越し負債」と「v3 推奨スコープ」を起点に、 v1 設計書 [nullco-v1.md](nullco-v1.md) **H 章 (Future Work)** の残項目を統合して再評価する。

v3 を **「Nullco を .NET Framework 案件まで届け、 SqlServer / PostgreSql で本番運用可能にする major 弾」** と位置付ける。 v2 が「SQL を書く量を減らす」だったのに対し、 v3 は「届く範囲と稼働環境を広げる」を主軸とする。

ステータスは仮置きで、 v3 着手時に再判断する想定。

---

## A. v2 で持ち越した負債

v2 設計書 G 章「v3 持ち越し負債」9 件の詳細 (現状、 リスク、 v3 方針)。 v3 の機能拡張に先立って、 または各機能の実装と同タイミングで返済する。

| ID | 項目 | 現状 | リスク | v3 方針 |
|---|---|---|---|---|
| **N-1** | enum underlying narrowing | Reader が `(T)reader.GetInt32(o)` 固定。 underlying が long / byte / short / ushort 等の場合に overflow / silent truncation | **Medium**: 64-bit flags enum で発生し得る | v3.0 H-7 `INullcoTypeHandler<T>` と統合、 もしくは `TypeMapping` に `EnumUnderlying` フィールドを追加し Reader を出し分け |
| **N-2** | NULL013 + CS8795 二重発生 | derivation 失敗時に NULL013 (warning) と partial method 未実装 (CS8795 error) が同時表示 | **Low**: ユーザー体感の冗長性のみ | NULL013 を error 昇格 (破壊的変更扱い)、 または失敗時に diagnostic-only stub method を emit して CS8795 を抑止 |
| **N-3** | NULL012 未再定義 | descriptor のみ存在、 emit 条件なし。 `AnalyzerReleases.Shipped.md` 記載済だが発火点が無い | **Low (docs)**: ユーザーから「未実装診断」と見える | `AnalyzerReleases.Unshipped.md` に deprecate or 再定義の方針を記載、 v3.0 の早い段階で確定 |
| **N-4** | `SqlTokenizer` 多重走査 | ParameterBinder / SqlRewriter / SelectProjectionAnalyzer 等が各々 `Tokenize` を呼んでおり、 同一 SQL に対して複数回走査 | **Low**: コンパイル時のみ。 大量メソッドで累積 | `TokenizeOnce` キャッシュを `QueryMethodParser` 段で 1 回算出し、 各 helper は IEnumerator 共有 (`EquatableArray<SqlToken>` で transform に持ち回し) |
| **N-5** | `Page<T>` × subquery wrap の ORDER BY 抜き出し | COUNT クエリ生成時に元 SQL を `SELECT COUNT(*) FROM (元 SQL)` で wrap するが、 末尾 ORDER BY を抜き出していない | **Medium-Low**: 大規模クエリで余分な ORDER BY が実行され遅延 | `SqlTokenizer` に「末尾 ORDER BY 検出」を追加 (N-4 と同 PR で実施可能)。 wrap 時に ORDER BY を除去 |
| **N-6** | `TypeMapping.DbType` を enum 化 | 現状 string DbType 名 (`"INTEGER"` / `"TEXT"` 等) | **Low**: 型安全性低い、 タイポリスク | v3.1 H-6 SqlServer/PostgreSql 本実装と一体で判断。 `System.Data.DbType` enum + dialect 固有 string の二段持ち |
| **N-7** | `FormatLimit` の dialect 拡張 | `Dialect.FormatLimit(limitExpr, offsetExpr)` は LIMIT/OFFSET 前提。 SqlServer の `OFFSET ... ROWS FETCH NEXT ... ROWS ONLY` 構文に未対応 | **Low**: SqlServer Dialect 着手時に必須 | v3.1 H-6 着手時に `IDialect.FormatLimitClause` のシグネチャを dialect 固有に拡張 |
| **N-8** | `SplitPredicates` LongestMatchFirst | derivation の述語分割が現在のキーワード集合に最適化済。 v3.2 で Between / Like / In / IsNull / Not を追加するとトークン境界事故の可能性 | **Low**: 述語拡張時にバグ顕在化 | 述語拡張時に Trie 化、 もしくは pratt-parser へ書き換え |
| **N-9** | char 空文字時の `IndexOutOfRangeException` | TypeMapping の char 経路で読み出し値が空文字列の場合に `s[0]` で例外 | **Low**: edge case (DB 側で長さ 0 の TEXT を返す稀有なケース) | nullable-or-default 戦略 (`s.Length == 0 ? '\0' : s[0]`) または NULL015 (data shape mismatch) で警告化 |

着手目安: **N-4 / N-5 は SqlTokenizer リファクタ 1 PR で同時返済**。 **N-1 / N-6 は v3.0 H-7 (TypeHandler) / v3.1 H-6 (SqlServer Dialect) の各 PR に内包**。 **N-2 / N-3 は v3.0 開始時の cleanup PR で先行処理** (descriptor 系の整理コストが安いため)。

---

## B. v2 で確定した CTO 判断のうち v3 で再評価する項目

v2 着手時に「v2 では不採用」「v2 では保留」と判断した項目を、 v3 のスコープ変化に伴って再評価する。 CTO 確定 (2026-05-17) により全 7 件の v3 での扱いを確定。

| 項目 | v2 での判断 | v3 で再評価する理由 | v3 での扱い (確定) |
|---|---|---|---|
| **NULL012** | descriptor のみ温存、 emit ロジック未実装 | N-3 と一体。 v3.2 で動的 SQL を扱うと「結果セットを返す SQL を NonQuery 経路に流す」検出が再び意味を持つ | [x] **deprecate 確定**。 v3.0 cleanup PR で descriptor + helper を完全削除、 `AnalyzerReleases.Unshipped.md` に **Removed** として記載 |
| **`[NullcoGenerateInterface]`** (H-9) | 不採用 (partial class + 手書き interface で十分) | DI コンテナ普及で `IUserRepository` 自動生成への需要が出る可能性。 ただし v3 では SqlServer / PostgreSql / Stored Proc など接続側の機能が優先 | [x] **不採用維持**。 ユーザー実装 (partial class + 手書き interface) を継続 |
| **`NullcoNamingConvention` Custom 拡張** (`Custom:Namespace.Type`) | 5 種固定で不採用 | v3.0 H-7 `INullcoTypeHandler<T>` で MetadataReference 経由のユーザー定義型探索基盤を整備するため、 同じ仕組みを NamingConvention にも適用可能 | [x] **v3.2 へ後ろ倒し** (CTO 確定 2026-05-17)。 v3.0 PR#5 着手時に発覚: column 名は **コンパイル時** に SQL リテラル化される設計なため、 ユーザー実装 `Convert(string)` は Generator から呼び出せない (in-memory compile + AssemblyLoad は性能/セキュリティ/cache 健全性で実用不可)。 v3.2 で **動的 WHERE と同時に column 展開を runtime SQL 構築化** し Custom を真に動作させる。 ABI 予約として `INullcoNamingConvention` interface のみ v3.0 で `Nullco.Abstractions` に確定 |
| **H-4 `BeginTransactionAsync`** | 不採用 (DI で代替可能) | v3.3 で OpenTelemetry / ILogger を入れると、 「トランザクション境界の Activity 計測」 が欲しくなる | [x] **v3.4 で再評価**。 AsyncLocal 採用是非は v3.3 着地後の使用感で判断 (現状ドラフト通り) |
| **`Custom:Namespace.Type` の MetadataReference 探索** | v2 では不採用、 H-5 satellite と連動と明記 | v3.0 H-7 で同基盤が必須 | [x] **v3.0 で INullcoTypeHandler 用に着地** (`MetadataReferenceScanner`、 D-5 原則の最初の適用)。 NamingConvention 拡張は上記の通り v3.2、 satellite Dialect 拡張は v4 候補に押し出し |
| **`[NullcoQueryFile]` ファイル未発見**: 専用 NULL016 | NULL009 (SQL must not be empty) で代用 | v3 で外部 SQL の使用が増えるなら専用 ID が欲しい | [x] **v3.2 で NULL016 新設**。 動的 WHERE `{{if}}` 文法エラーの NULL017 と同時着地 |
| **JOIN 結果のネスト/結合マッピング** (v1 H-8 残) | v2 では未着手 | v3.2 Query DSL 完成と Stored Proc + 複数 result set 対応の延長で必要 | [x] **先送り**。 v3.2 スコープから削除、 **v4 候補** |

---

## C. v3 スコープ提案

v3 を 4 波 + polish に分割する。 各波で **「狙い」 / 「実装範囲」 / 「依存」 / 「優先度根拠」** を併記。

### v3.0 — Foundation & Reach Prep (= 「v2 の負債返済 + .NET Framework / Abstractions 基盤」)

v3.1 以降の機能拡張に先立って整える基盤層。 v3.0 単独でもユーザー価値あり (`Nullco.Abstractions` で `Page<T>` を消費者側に公開可能)。

| 項目 | 狙い | 実装範囲 | 依存 | 優先度根拠 |
|---|---|---|---|---|
| **N-2 / N-3 cleanup** | v2 持ち越し診断負債の解消 | NULL013 と CS8795 二重発生対策 (stub emit or error 昇格)、 **NULL012 deprecate 確定** (descriptor + helper を完全削除、 `AnalyzerReleases.Unshipped.md` に **Removed** 記載) | なし | 設計判断のみで完結、 v3 着手最初の commit に適する |
| **N-4 / N-5 SqlTokenizer 共有** | ホットパス外性能改善 + Page<T> COUNT 最適化 | `EquatableArray<SqlToken>` を `QueryMethodModel` に持ち回し。 SelectProjectionAnalyzer / ParameterBinder / SqlRewriter / SelectProjectionRewriter を共有化。 末尾 ORDER BY 検出と subquery wrap 時の除去 | N-2/N-3 完了後 | リファクタ単発 PR、 後段の動的 WHERE / Stored Proc 着手時の負債を先払い |
| **H-13** `netstandard2.0` / `net48` polyfill | .NET Framework 案件 / Unity / 旧 Xamarin への到達 | 生成コード側 (sandbox から呼ばれる側) を `netstandard2.0` でも動くよう `IAsyncEnumerable` polyfill / `await using` フォールバック / `IsExternalInit` shim 等を `Nullco.Abstractions` に同梱。 **依存パッケージ詳細は下記参照** | `Nullco.Abstractions` 先行 | Generator 自体は `netstandard2.0` 継続。 生成コード TFM を multi-target した瞬間ユーザー側で動くようになるため Reach 拡大効果が大きい |
| **H-12** `Nullco.Abstractions` 分離 | `Page<T>` 等の実行時型を消費者プロジェクトに公開、 ライブラリ作者が API 戻り値型として使用可能に | `Page<T>` / 将来の `INullcoTypeHandler<T>` interface / polyfill shim を `Nullco.Abstractions.dll` (netstandard2.0 single-target) として `dotnet new classlib` で新設。 既存 `Nullco` (Generator) が `Nullco.Abstractions` を NuGet 依存として参照、 ユーザーは自動取得 | H-13 と同 PR で着地 | Generator 出力が `Nullco.Generated.Page<T>` 等を参照する現行設計では「Repository を library で公開して上流から消費」が成立しない。 v3.1 SqlServer / PostgreSql で API 化したい組織からの需要に直結 |
| **H-7** `INullcoTypeHandler<T>` + N-1 enum narrowing | enum narrowing (N-1 返済) + TextStored 拡張 (CSV / JSON / NodaTime Instant 等) を一手にカバー | `INullcoTypeHandler<T>` interface を `Nullco.Abstractions` に追加 (`DbType TargetDbType { get; }` / `void Set(DbParameter p, T value)` / `T Get(DbDataReader r, int ordinal)`)。 Generator は **D-5 共通スキャナ (`MetadataReferenceScanner`)** で実装を発見し、 該当 T のパラメータ/Reader をハンドラ呼び出しに差し替える。 enum underlying (byte/short/int/long/ushort/uint/ulong/sbyte) は emitter で分岐 (TypeHandler 経路を経由しない built-in fallback として実装)。 **`INullcoNamingConvention` interface は ABI 予約として同 PR で配置するが、 Custom NamingConvention 実装の Generator 連携は v3.2 動的 SQL と同時** (B 章参照) | H-12 (Abstractions 必須)、 H-13 (polyfill 経由で interface 配布) | enum underlying narrowing (N-1) を統合して返済できる。 SqlServer / PostgreSql で必要な dialect 固有型 (e.g., `NpgsqlPoint`) も同基盤で吸収 |

#### H-13 polyfill 依存パッケージ詳細

`Nullco.Abstractions` (netstandard2.0 single-target) で必要な NuGet 依存と自前 shim:

**NuGet 依存 (公式 Microsoft + .NET Foundation のみに限定)**:
- `Microsoft.Bcl.AsyncInterfaces` (>= 8.0.0): `IAsyncEnumerable<T>` / `IAsyncDisposable` / `IAsyncEnumerator<T>` polyfill
- `System.Memory` (>= 4.5.5): `Span<T>` / `Memory<T>` (Generator 出力で使う可能性)
- `System.Threading.Tasks.Extensions` (>= 4.5.4): `ValueTask<T>` polyfill

**自前 shim (`Nullco.Abstractions/Polyfills/` 配下、 `internal` 公開範囲)**:
- `IsExternalInit.cs` — record の init accessor 対応 (`System.Runtime.CompilerServices.IsExternalInit`)
- `NullableAttributes.cs` — `MaybeNullWhen` / `NotNullWhen` / `AllowNull` / `DisallowNull` 等 (`System.Diagnostics.CodeAnalysis`)
- `DateOnlyShim.cs` / `TimeOnlyShim.cs` — `net6.0+` では BCL の native、 `netstandard2.0` / `net48` 経路では internal shim で代替 (ただし TypeMapping は string TextStored 経路なので、 shim 自体は ReaderMappingEmitter が出力する parse 経路のみ必要)

**選択方針**:
- NuGet 依存は **Microsoft 公式 + 安定版のみ** に限定 (`PolySharp` 等の第三者 polyfill は避ける) → メンテコスト最小化
- 自前 shim は **internal** で配布 (公開しない、 ユーザー側 ambiguous reference を回避)
- `DateOnly` / `TimeOnly` は v2 H-8 で TextStored 経路 (parse 経由) なので、 polyfill 自体の必要性は低い (`net6.0+` 環境では BCL を使い、 それ未満では `DateOnly` 型を使わない / シリアライズしないという制約)

### v3.1 — Database Reach (= 「実 DB で動かせる Dialect 群」)

SqlServer / PostgreSql / Oracle の 3 つの本格 dialect 対応で本番案件への到達範囲を最大化する波。 satellite NuGet 分離方針は [ADR-001](../adr/001-satellite-nuget-and-incremental-source-generator.md) の決定に従う。

| 項目 | 狙い | 実装範囲 | 依存 | 優先度根拠 |
|---|---|---|---|---|
| **H-6 (本格)** `SqlServerDialect` | SQL Server 案件への到達 | `OFFSET ... ROWS FETCH NEXT ... ROWS ONLY` 構文 (SQL Server 2012+、 N-7 で `IDialect.FormatLimitClause` 拡張)、 `@p` プレースホルダ、 `[...]` 識別子クォート、 `uniqueidentifier` Native、 `datetimeoffset` Native。 **TVP / SqlBulkCopy は scope 外** (v3.4 C 章「スコープ外」項参照、 Nullco の思想として実装しない)。 **互換性 (SQL 2008 以下) が必要な場合は `TOP + ROW_NUMBER()` 実装も考えられる**ことをコメントで残す | v3.0 H-7、 N-7 | エンタープライズ案件で最大需要 |
| **H-6 (本格)** `PostgreSqlDialect` | PostgreSQL 案件への到達 | `:name` プレースホルダ + `Postgres` alias (Npgsql の慣習に合わせる、 `$1` numbered 形式は将来必要なら別 PR)、 `"..."` 識別子クォート、 `uuid` Native、 `timestamptz` Native、 標準型 (text/integer/bigint/numeric/bytea)。 **配列型 (`text[]` ↔ `string[]`)・ JSONB・ RETURNING・ COPY はすべて v3.5 PostgreSql 拡張 PR に集約** (ADO.NET 抽象で Provider 固有機能を扱うため Provider 一括対応が scope 整合的) | 同上 | OSS / 中規模スタートアップで需要拡大中 |
| **H-6 (本格)** `OracleDialect` | Oracle Database 案件への到達 | `:name` プレースホルダ (Oracle 慣習、 ODP.NET 互換)、 `"..."` 識別子クォート (大文字小文字保持) or quote なし (大文字に正規化)、 `OFFSET m ROWS FETCH NEXT n ROWS ONLY` (Oracle 12c+) — 互換性のため `ROWNUM` ベースの実装余地もコメントで残す。 `Guid` → `RAW(16)` Native or `VARCHAR2(36)`、 `DateTimeOffset` → `TIMESTAMP WITH TIME ZONE` | 同上 | エンタープライズ Oracle 案件への到達範囲拡大、 SqlServer / PostgreSql と並ぶ第 3 の本格 dialect |
| **H-5** satellite NuGet 分離方針 | 本体配布サイズと Dialect 独立リリースサイクルの両立判断 | **[ADR-001](../adr/001-satellite-nuget-and-incremental-source-generator.md) の決定に従う** (v3 では本体同梱、 v4 で再評価) | ADR-001 | Incremental Source Generator の cache 健全性と satellite 分離は両立困難 — ADR-001 で代替案 5 件を比較して決定 |
| **N-6** `TypeMapping.DbType` enum 化 | 型安全性向上 | string `"INTEGER"` から `System.Data.DbType.Int32` への移行。 dialect 固有 string (`"uniqueidentifier"` / `"RAW(16)"` 等) は別フィールド `NativeTypeName` に分離 | H-6 と同 PR | SqlServer / PostgreSql / Oracle 実装で `Native` storage が増えるタイミングで型不整合の温床が拡大するため、 同時着地が合理的 |

### v3.2 — Query DSL Completion (= 「動的 SQL / Stored Proc / Derivation 拡張」)

v2 で着地した Query Derivation / Auto-SELECT / Page<T> を補完し、 「SQL を書く量を減らす」フェーズの完成形に近づける波。

| 項目 | 狙い | 実装範囲 | 依存 | 優先度根拠 |
|---|---|---|---|---|
| **H-3 残** 動的 WHERE + **Custom NamingConvention 本実装** + **QuoteIdentifier emit 統合** | NULL 引数で句スキップ、 検索画面で常用 + v3.0/v3.1 からの繰り越し 2 件 | **DSL 文法は v3.2 開始時に POC で確定** (下記比較軸参照)。 (a) MyBatis 風 `{{if name != null}} AND name = @name {{/if}}` vs (b) Razor 風 `@if (name != null) { AND name = @name }`。 動的 ORDER BY (`{@orderBy}`) は v2 で済。 **同 PR で column 名展開を runtime SQL 構築化** (現状の SQL リテラル焼き込みから、 生成コード内の `__nullcoNaming.Convert("UserName")` 呼び出し経路へ移行) し、 v3.0 で interface 予約だけしていた `INullcoNamingConvention` Custom 実装を Generator 連携で動作させる。 **同タイミングで `MethodNameQueryParser` 全体に `dialect.QuoteIdentifier(...)` を注入** (v3.1 で各 dialect の QuoteIdentifier 実装は確定したが derived query SQL 生成経路で未呼び出し、 mixed-case column / Custom NamingConvention 出力対応のため必須) | v3.0 N-4 (SqlTokenizer 共有)、 v3.0 PR#5 (interface 予約)、 v3.1 各 dialect (QuoteIdentifier 実装)、 NULL017 (文法エラー) | Query Derivation でカバー不能な動的検索条件のニーズが高い。 動的 WHERE 実装で SQL リテラル化を一度崩すタイミングで Custom NamingConvention + QuoteIdentifier 統合を同時に実施するのが scope 効率最大 |
| **Query Derivation 拡張** | 述語語彙の拡充で derivation だけで書ける範囲を拡大 | `Between` / `Like` / `In` / `IsNull` / `Not` / `Exists` 述語、 multi-key OrderBy (`OrderByCreatedAtDescThenByNameAsc`)、 `Page<T> FindByStatus(string status, int pageSize, int pageIndex)` (Page<T> × Derivation 連動)、 `Update` 動詞 (`UpdateEmailById(int id, string email)`) | N-8 (SplitPredicates Trie 化)、 v2 既存 Derivation 基盤 | v2 で着地した基盤の上に lego 的に積めるため低コスト、 ユーザー体感への寄与が大きい |
| **H-1 残** Stored Procedure | レガシー DB / 既存 SP 資産への対応 | `[NullcoStoredProcedure("sp_GetUser")]` 属性。 `CommandType.StoredProcedure` で発行。 OUT パラメータ表現は **専用 Wrapper 型 (e.g. `StoredProcedureResult<T>`) or ADO.NET ネイティブ型 (`DbParameter`)** を採用。 データ取得の実装はユーザー責務とする。 複数 result set は `(IReadOnlyList<A>, IReadOnlyList<B>)` Tuple 戻り対応 | なし | エンタープライズ SQL Server / Oracle 案件で需要、 v3.1 dialect 群と同時期にあると訴求が強い |
| **NULL016 / NULL017** 新設 | 外部 SQL ファイル / 動的 WHERE 文法エラーの専用診断 | NULL016: `[NullcoQueryFile("missing.sql")]` ファイル未発見、 NULL017: 動的 WHERE 構文 (採用文法に依存) の閉じ忘れ / 不正な条件式 | 動的 WHERE 実装と同 PR | descriptor 追加で `AnalyzerReleases.Shipped.md` 更新は v3 で 1 回にまとめたい |

注: **JOIN ネスト (v1 H-8 残)** は v3.2 スコープから削除 (v4 候補)。 B 章の確定に従う。

#### 動的 WHERE: (a) MyBatis 風 vs (b) Razor 風 比較軸 (v3.2 POC で評価)

| 観点 | (a) MyBatis 風 `{{if cond}} ... {{/if}}` | (b) Razor 風 `@if (cond) { ... }` |
|---|---|---|
| 構文衝突 | v2 `{@name}` 構造的 placeholder と相性良 (`{{` で識別) | `@` が既存パラメータ `@id` と衝突しやすい |
| Parser 実装 | SqlTokenizer 拡張で軽量 | Razor parser dependency or 独自実装 (重い) |
| 式評価 | 単純条件 (`name != null`) のみサポート、 複雑式は禁止 | C# 完全式 (Roslyn 構文木解析が必要) |
| IDE サポート | なし (.sql ファイル内) | ある程度 (Razor 拡張子 .cshtml 化が必要、 現実的に困難) |
| 学習コスト | 既存 MyBatis ユーザーに馴染み | C# 開発者に馴染み |
| CTO 所感 | **推奨** (v2 との相性、 parser 軽量) | 検討余地あり |

POC 評価で (a) MyBatis 風採用、 (b) Razor 風採用、 ハイブリッド (条件式は C# 風、 ブロックは MyBatis 風) のいずれかを **v3.2 着手時に確定**。

### v3.3 — Operations (= 「観測性と運用基盤」)

本番運用 (v3.1 で SqlServer/PostgreSql に到達した後) に必要な観測性 / 接続管理 / テスト / 配布周り。

| 項目 | 狙い | 実装範囲 | 依存 | 優先度根拠 |
|---|---|---|---|---|
| **H-11** OpenTelemetry / `ILogger` | 本番稼働時の SQL トレース / メトリクス | `ActivitySource("Nullco")` を生成コードに埋め込み、 SQL / 経過時間 / 行数を tag。 `ILogger` 連携は `[NullcoLogger]` プロパティ受け + `LoggerMessage` 高速ロギング。 `System.Diagnostics.Metrics` で QPS / latency | なし (v3.1 までの生成コード基盤) | v3.1 で本番到達した瞬間「動いてるが見えない」状態を解消、 採用検討時のチェック項目を満たす |
| **H-10** 名前付き接続 / `Func<DbConnection>` | 読み書き分離、 短命接続のユースケース | `[NullcoConnection("read")]` / `[NullcoConnection("write")]` の named resolve、 `Func<DbConnection>` メンバー対応 (メソッド呼び出しごとに `await using` でクローズ、 connection pool 前提) | なし | CQRS / read replica 構成のユーザーに直結。 H-11 と同期で本番ユーザビリティが揃う |
| **H-15** Testcontainers / BenchmarkDotNet | 実 DB 統合テスト / Dapper・EF Core 比較 | `tests/Nullco.IntegrationTests` に PostgreSql / SqlServer container baseline 追加。 `tests/Nullco.Benchmarks` 新設で Dapper / EF Core / 手書き ADO.NET との比較 | v3.1 H-6 完了 | 「Sqlite だけ動く」を脱した瞬間に CI で実 DB 検証する基盤が必要、 採用判断材料としても効果大 |
| **H-16** DocFX / `dotnet new` template / Roslyn CodeFix | ユーザー導線整備 | DocFX で API ドキュメント生成、 `dotnet new nullco-repo` テンプレート、 `[NullcoQuery]` 付与時に `partial` 修飾子を自動付与する CodeFix | なし | v3.3 末尾で「動くもの + 観測 + ドキュメント + 導入導線」が揃う |

### v3.4 — Polish (= 「需要次第の磨き込み」)

v3.3 着地後のユーザーフィードバックを見て採択する候補群。 必須ではない。

| 項目 | 狙い | 実装範囲 | 依存 | 優先度根拠 |
|---|---|---|---|---|
| **H-4** `BeginTransactionAsync` スコープ API | DI 不使用環境での横断トランザクション | `await using var scope = repo.BeginTransactionAsync()` で `AsyncLocal<DbTransaction?>` に格納、 同一 AsyncLocal を持つ複数 Repository が自動参加。 v2 の DbTransaction? 引数方式と共存 | v3.3 H-11 (Activity 計測と連動) | v2 で「DI で代替可能」と判断したが、 V3.3 で OpenTelemetry が入ると Activity 境界として有用 |
| **NULL012 完全廃止 or 再定義** | v3.0 で `Unshipped.md` 記載した方針の本適用 | deprecate なら descriptor + helper を完全削除、 再定義なら新 emit 条件を実装 | v3.0 N-3 で方針確定済 | 表面化していない負債の最終解消 |
| **PostgreSql 配列型 + COPY + JSONB** (v3.1 H-6 持ち越し) | PostgreSql Provider 固有機能を一括対応 (RETURNING は v3.4 PR#24 で着地済) | 配列型 (`text[]` ↔ `string[]`、 `int[]` 等): `EntityShapeAnalyzer` で array property 検出、 新 `TypeStorageKind.ArrayStored` 追加、 `ReaderMappingEmitter` が `reader.GetFieldValue<T[]>(o)` を emit。 COPY は `[NullcoCopyFrom]` 属性、 JSONB は `JsonDocument` / `JsonElement` 経由 | v3.1 PostgreSqlDialect | ADO.NET 抽象で Provider 固有機能 (Npgsql 固有型) を扱うため Provider 一括対応が scope 整合的、 需要発生してから着手 |

#### スコープ外 (Nullco の思想として実装しない、 ドキュメント記載のみ)

CTO 確定 (2026-05-17): Nullco は **「シンプルな SQL を partial method + Generator で boilerplate ゼロ化する」** ことを目的とするライブラリで、 **システム全 SQL をまかなう汎用 OR マッパーを目指さない**。 以下の Provider 固有 / 高度最適化機能は **scope 外** とし、 該当ユーザーは raw ADO.NET / 各 Provider SDK を直接使う想定:

- **TVP (SqlServer Table-Valued Parameter)**: `SqlDbType.Structured` + `dbo.TypeName` で 100+ id 等を 1 パラメータで送る最適化。 用途自体は理解されているが、 Provider 固有性が高い (Microsoft.Data.SqlClient 必須、 DB 側に `CREATE TYPE` 必要)。 該当ユーザーは `[NullcoOutput]` パターンと同様 `SqlParameter` を直接組み立てて `cmd.Parameters.Add` 経由で使う運用を推奨
- **SqlBulkCopy (SqlServer 大量 INSERT)**: 数千〜数万件 INSERT 高速化。 高性能だが Nullco の「単純 CRUD 簡略化」 とは別軸。 該当ユーザーは `Microsoft.Data.SqlClient.SqlBulkCopy` を直接使う
- 上記いずれも `[NullcoConnection]` で取得した `DbConnection` を `SqlConnection` にキャストして利用可能 (Nullco 内では非サポート)。 サンプルコードを将来 DocFX `getting-started.md` に追記検討

---

## D. 設計原則の継承 + v3 で追加する原則

v1 / v2 で固めた原則は v3 でも維持する。

- **G 章 (cache 健全性)**: 中間モデルに `ISymbol` / `SyntaxNode` を含めない、 `EquatableArray<T>` 経由
- **B 章 (pipeline 規律)**: `INamedTypeSymbol` lookup は transform 内、 `Combine(CompilationProvider)` を後段で使わない
- **t-wada 流 TDD**: Red → Green → 三角測量 → Refactor
- **CLAUDE.md**: コメント最小、 不要抽象化禁止、 Conventional Commits (英語)、 dotnet build 0 warnings 維持
- **D-1 (v2)**: Diagnostic を新規追加するときは `AnalyzerReleases.Shipped.md` を必ず更新
- **D-2 (v2)**: SQL トークナイザを 1 箇所に集約し、 ParameterBinder / SqlRewriter / 動的 SQL から共通利用
- **D-3 (v2)**: 既存属性の semantics を変更しない (互換維持)。 新機能は新属性または既存属性のオプションパラメータで追加

v3 で新規追加する原則 (案):

- **D-4 (v3)**: `Nullco.Abstractions` 分離後、 **生成コードは `Nullco.Abstractions` 公開型のみを参照する**。 Generator 内部型 (Models 配下の record struct 等) を生成コードに漏らさない。 ユーザーが Repository を library に格納し他プロジェクトから消費する経路を成立させるための原則
- **D-5 (v3)**: **MetadataReference 探索基盤を 1 箇所に集約**。 `INullcoTypeHandler<T>` / Custom NamingConvention / satellite Dialect (`[NullcoDialect("...")]`) はいずれも `Compilation.References` を走査する。 各々が独立スキャナを持つと N-4 と同じ多重走査負債を作るため、 共通の `MetadataReferenceScanner` (transform 内 1 回呼び出し) を整備する
- **D-6 (v3)**: **TFM 分岐は生成コード側のみ**。 Generator アセンブリは `netstandard2.0` 固定 (Roslyn 制約)、 `Nullco.Abstractions` は `netstandard2.0` single-target、 生成コードは `<TargetFramework>` を見て polyfill 呼び出しを出し分け。 Generator パイプラインに TFM 分岐ロジックを持ち込まない (キャッシュ複雑化を回避)

---

## E. 未確定事項 (v3 着手前に決める)

CTO 確定 (2026-05-17) により全 10 件を確定。 v2 と同じく `[x]` で結果を記録。

- [x] **`INullcoTypeHandler<T>` の DI 注入方法**: **(a) MetadataReference 探索採用**。 Generator 時点で実装型を発見しシングルトン生成、 コンパイル時に全解決。 (b) ctor 注入や (c) `IServiceProvider` は DI 必須でハードル高く不採用
- [x] **`Nullco.Abstractions` の Target Framework**: **`netstandard2.0` single-target 確定**。 multi-target は polyfill 複雑化を招き、 D-6 (TFM 分岐は生成コード側のみ) と整合させる
- [x] **SqlServerDialect の OFFSET 句方言**: **SQL Server 2012+ の `OFFSET ROWS FETCH NEXT` 採用**。 ただし「互換性が必要なら `TOP + ROW_NUMBER()` 実装も考えられる」というコメントを実装内に残す (SQL 2008 以下はサポート対象外)
- [x] **Stored Procedure の OUT 引数表現**: **専用 Wrapper 型 (e.g. `StoredProcedureResult<T>`) or ADO.NET ネイティブ型 (`DbParameter`) 採用**。 データ取得の実装はユーザー責務とする。 async 親和性を優先し `out` / `ref` C# 引数は採らない
- [x] **動的 WHERE の DSL 文法**: **(a) MyBatis 風 vs (b) Razor 風の比較検討**。 v3.2 の最初に POC を実施し評価軸 (C v3.2 §動的 WHERE 比較表) で確定。 CTO 所感は (a) MyBatis 風推奨
- [x] **H-13 polyfill の依存パッケージ選択**: **C v3.0 H-13 項に詳細記載**。 `Microsoft.Bcl.AsyncInterfaces` / `System.Memory` / `System.Threading.Tasks.Extensions` の Microsoft 公式 3 個に限定、 `IsExternalInit` / `NullableAttributes` / `DateOnlyShim` / `TimeOnlyShim` は internal 自前 shim。 `PolySharp` 等の第三者は避ける
- [x] **NULL012 の最終扱い**: **deprecate 確定**。 v3.0 cleanup PR で descriptor + helper を完全削除、 `AnalyzerReleases.Unshipped.md` に **Removed** として記載
- [x] **satellite NuGet の命名 / 分離**: **[ADR-001](../adr/001-satellite-nuget-and-incremental-source-generator.md) の決定に従う**。 v3 では本体同梱 (D 採用)、 NuGet パッケージは `Nullco` (Generator) + `Nullco.Abstractions` (runtime) の 2 個に固定。 命名問題自体が消滅 (satellite 分離しないため)
- [x] **`Custom:Namespace.Type` NamingConvention 採用可否**: **v3.0 では interface 予約のみ、 真の動作は v3.2 で着地** (CTO 確定 2026-05-17、 v3.0 PR#5 着手時の発見による方針変更)。 column 名は **コンパイル時に SQL リテラル化** される現行設計のため、 ユーザー実装 `Convert(string)` を Generator から呼び出せない。 in-memory compile + AssemblyLoad は性能 / セキュリティ / Generator cache 健全性で実用不可と判断。 v3.2 で動的 WHERE 実装に伴い column 展開を **runtime SQL 構築化** する PR で同時に Custom を動作させる方針。 `INullcoNamingConvention` interface は v3.0 で `Nullco.Abstractions` に確定し ABI を予約済
- [x] **JOIN ネスト対応の範囲**: **v3 範囲外、 v4 候補**。 v3.2 スコープから削除し、 v4 で 1-N / N-M / 任意 JOIN の範囲を再設計

---

## F. 推奨される最初の 1 PR (v3 着手時)

**v3.0 着手前に [ADR-001](../adr/001-satellite-nuget-and-incremental-source-generator.md) を確定** すること。 satellite NuGet 分離方針 (本体同梱 vs 分離) は v3.1 H-6 dialect 群の実装パターンを決定する大きな分岐点であり、 v3 全体の NuGet 配布構成にも影響するため、 ロードマップ消化前に Accepted 状態にしておく必要がある。

ADR-001 確定後、 ロードマップ消化を始める最初の commit としては、 **N-2 / N-3 cleanup PR** が小さく独立しており、 後段の作業に影響を与えない (descriptor 整理 + NULL012 deprecate のみ)。 続いて **N-4 / N-5 SqlTokenizer 共有 PR** で v2 持ち越し負債を 1 段返済し、 ここまでで v3.0 の半分が消化される。

その後 **`Nullco.Abstractions` 新設 PR** (H-12) を `dotnet new classlib` で起こし、 `Page<T>` を移動。 Generator 側の `using Nullco.Generated;` を `using Nullco.Abstractions;` に置換 (D-4 新原則の最初の適用)。 ここまでが「v3 の足場固め」として TDD で実施可能な最小単位。

H-13 polyfill (.NET Framework 到達) と H-7 (INullcoTypeHandler + N-1 enum narrowing、 `INullcoNamingConvention` interface は ABI 予約のみ) は `Nullco.Abstractions` 配布が前提なので、 上記 3 PR の後に着手する。 Custom NamingConvention の Generator 連携は v3.2 動的 WHERE と同時 (B 章参照)。

---

## G. v3 完了時の目標像

v2 → v3 で何が変わるか、 ユーザーから見て何が便利になるか。

| 観点 | v2 | v3 |
|---|---|---|
| TFM 到達範囲 | `net8.0+` (生成コード) | `netstandard2.0` + `net48` + `net8.0+` (polyfill 経由) |
| 配布アセンブリ | `Nullco` 単体 | `Nullco` (Generator + 全 dialect 同梱) + `Nullco.Abstractions` (runtime) の 2 NuGet 構成 ([ADR-001](../adr/001-satellite-nuget-and-incremental-source-generator.md)) |
| Repository の公開 | 同一プロジェクト内で消費前提 | library に格納して上流プロジェクトから消費可能 (`Page<T>` / `INullcoTypeHandler<T>` 等が `Nullco.Abstractions` 公開型) |
| Naming Convention | 5 種固定 (`SnakeCase` 等) | 5 種固定 (v3.0)、 + Custom (`Custom:Namespace.Type`) は v3.2 動的 WHERE と同時に実装 |
| 動作する DB | Sqlite (実用)、 SqlServer / PostgreSql (スタブのみ) | Sqlite + SqlServer + PostgreSql + **Oracle** すべて本番稼働可能 (PostgreSql 配列型 / JSONB / RETURNING / COPY は v3.5 polish) |
| 型対応 | enum / Guid / DateOnly 等 4-storage で標準型のみ | + `INullcoTypeHandler<T>` でユーザー定義型 (NodaTime / Vogen Value Object 等) |
| enum underlying | int 固定 (overflow リスク) | long / byte / short / ushort 等 underlying narrowing 対応 |
| 動的 SQL | 動的 ORDER BY / LIMIT のみ | + 動的 WHERE (DSL は v3.2 POC で MyBatis 風 vs Razor 風から確定) |
| Stored Procedure | 非対応 | `[NullcoStoredProcedure]` で OUT (Wrapper 型 or `DbParameter`) / 複数 result set 対応 |
| Query Derivation 述語 | 等価のみ | + Between / Like / In / IsNull / Not / Exists |
| Query Derivation 動詞 | Find / Get / Count / Delete | + Update |
| OrderBy | 単一キー | multi-key (`OrderByCreatedAtDescThenByNameAsc`) |
| Page<T> × Derivation | 別個 | 連動 (`Page<T> FindByStatus(…, pageSize, pageIndex)`) |
| JOIN | 非対応 (各 SQL 個別取得) | **v3 範囲外 (v4 候補)** |
| 観測性 | なし | OpenTelemetry Activity + `ILogger` + Metrics |
| 接続パターン | 単一接続メンバー | 名前付き接続 (`[NullcoConnection("read")]`) + `Func<DbConnection>` |
| トランザクション | DbTransaction? 引数のみ | + `BeginTransactionAsync` スコープ API (v3.4) |
| テスト基盤 | Sqlite in-memory only | + Testcontainers PostgreSql / SqlServer + BenchmarkDotNet |
| ドキュメント | 設計書のみ | + DocFX 生成 API ドキュメント + `dotnet new nullco-repo` テンプレート + CodeFix |
| Diagnostic | 13 件中 12 件発火 | NULL012 deprecate (Removed)、 NULL016 / NULL017 新設で実発火 13 件以上 |

v3 完了時には **「.NET Framework 4.8 の Web Forms プロジェクトに導入し、 SqlServer / Oracle に接続して `Page<T> FindActiveUsersByEmail(string email, int pageSize, int pageIndex)` が SQL ゼロで動き、 OpenTelemetry で SQL レイテンシが Datadog に出る」** という想定シナリオが成立する。 v2 の「単純 CRUD は SQL ゼロ」を保ちつつ、 稼働環境と観測手段が本番水準に揃う。

---

## Critical Files (v3 着手時点で新設/改変が見込まれるもの)

- [docs/adr/001-satellite-nuget-and-incremental-source-generator.md](../adr/001-satellite-nuget-and-incremental-source-generator.md) (新規、 v3.0 着手前) — ADR-001
- src/Nullco.Abstractions/Nullco.Abstractions.csproj (新規、 v3.0 H-12) — `dotnet new classlib -f netstandard2.0`
- src/Nullco.Abstractions/Page.cs (移動、 v3.0 H-12) — v2 の `Page<T>` を移設
- src/Nullco.Abstractions/INullcoTypeHandler.cs (新規、 v3.0 H-7)
- src/Nullco.Abstractions/Polyfills/ (新規、 v3.0 H-13) — `IsExternalInit` / `NullableAttributes` / `DateOnlyShim` / `TimeOnlyShim` (internal)
- src/Nullco/Parsing/MetadataReferenceScanner.cs (新規、 v3.0 D-5) — TypeHandler / Custom NamingConvention / Dialect 共通スキャナ
- src/Nullco/Parsing/SqlTokenizer.cs (改変、 v3.0 N-4/N-5) — `TokenizeOnce` キャッシュ + 末尾 ORDER BY 検出
- src/Nullco/Dialects/SqlServerDialect.cs (新規、 v3.1 H-6) — 本体同梱 (ADR-001 D 採用)
- src/Nullco/Dialects/PostgreSqlDialect.cs (新規、 v3.1 H-6) — 本体同梱
- src/Nullco/Dialects/OracleDialect.cs (新規、 v3.1 H-6) — 本体同梱、 第 3 の本格 dialect
- src/Nullco/Parsing/QueryDerivationParser.cs (改変、 v3.2) — Between/Like/In/IsNull/Not/Exists/Update + multi-key OrderBy
- src/Nullco/Parsing/DynamicWhereParser.cs (新規、 v3.2 H-3) — DSL 文法は v3.2 POC で確定
- src/Nullco/Emit/StoredProcedureEmitter.cs (新規、 v3.2 H-1)
- src/Nullco/Emit/ActivityEmitter.cs (新規、 v3.3 H-11)
- tests/Nullco.IntegrationTests/SqlServer/ (新規、 v3.3 H-15)
- tests/Nullco.IntegrationTests/PostgreSql/ (新規、 v3.3 H-15)
- tests/Nullco.IntegrationTests/Oracle/ (新規、 v3.3 H-15)
- tests/Nullco.Benchmarks/ (新規、 v3.3 H-15)
- docfx.json (新規、 v3.3 H-16)
- templates/nullco-repo/ (新規、 v3.3 H-16)
