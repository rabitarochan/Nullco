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

v2 着手時に「v2 では不採用」「v2 では保留」と判断した項目を、 v3 のスコープ変化に伴って再評価する。

| 項目 | v2 での判断 | v3 で再評価する理由 | v3 での扱い (現時点案) |
|---|---|---|---|
| **NULL012** | descriptor のみ温存、 emit ロジック未実装 | N-3 と一体。 v3.2 で動的 SQL を扱うと「結果セットを返す SQL を NonQuery 経路に流す」検出が再び意味を持つ | v3.0 で `Unshipped.md` に方針記載 → deprecate (warning suppression)、 もしくは「SELECT 系 SQL を NonQuery 経路で実行している場合の警告」に再定義 |
| **`[NullcoGenerateInterface]`** (H-9) | 不採用 (partial class + 手書き interface で十分) | DI コンテナ普及で `IUserRepository` 自動生成への需要が出る可能性。 ただし v3 では SqlServer / PostgreSql / Stored Proc など接続側の機能が優先 | **v3 でも不採用** (v3.4 polish 段階で需要観察。 必要なら v3.5 candidate) |
| **`NullcoNamingConvention` Custom 拡張** (`Custom:Namespace.Type`) | 5 種固定で不採用 | v3.0 H-7 `INullcoTypeHandler<T>` で MetadataReference 経由のユーザー定義型探索基盤を整備するため、 同じ仕組みを NamingConvention にも適用可能 | **v3.0 で `Custom:Namespace.Type` 採用検討**。 INullcoTypeHandler の MetadataReference scanner を共通化 |
| **H-4 `BeginTransactionAsync`** | 不採用 (DI で代替可能) | v3.3 で OpenTelemetry / ILogger を入れると、 「トランザクション境界の Activity 計測」 が欲しくなる | **v3.4 で再評価**。 AsyncLocal 採用是非は v3.3 着地後の使用感で判断 |
| **`Custom:Namespace.Type` の MetadataReference 探索** | v2 では不採用、 H-5 satellite と連動と明記 | v3.0 H-7 で同基盤が必須 | INullcoTypeHandler / NamingConvention / Dialect で共通スキャナを実装 (D-4 新原則) |
| **`[NullcoQueryFile]` ファイル未発見**: 専用 NULL016 | NULL009 (SQL must not be empty) で代用 | v3 で外部 SQL の使用が増えるなら専用 ID が欲しい | **v3.2 で NULL016 新設候補**。 動的 WHERE `{{if}}` 文法エラーの NULL017 と同時着地 |
| **JOIN 結果のネスト/結合マッピング** (v1 H-8 残) | v2 では未着手 | v3.2 Query DSL 完成と Stored Proc + 複数 result set 対応の延長で必要 | **v3.2 で限定対応**: 1-N の親に子コレクションを詰めるパターンのみ。 任意 JOIN 全般は v4 候補 |

---

## C. v3 スコープ提案

v3 を 4 波 + polish に分割する。 各波で **「狙い」 / 「実装範囲」 / 「依存」 / 「優先度根拠」** を併記。

### v3.0 — Foundation & Reach Prep (= 「v2 の負債返済 + .NET Framework / Abstractions 基盤」)

v3.1 以降の機能拡張に先立って整える基盤層。 v3.0 単独でもユーザー価値あり (`Nullco.Abstractions` で `Page<T>` を消費者側に公開可能)。

| 項目 | 狙い | 実装範囲 | 依存 | 優先度根拠 |
|---|---|---|---|---|
| **N-2 / N-3 cleanup** | v2 持ち越し診断負債の解消 | NULL013 と CS8795 二重発生対策 (stub emit or error 昇格)、 NULL012 を `Unshipped.md` で deprecate 確定 | なし | 設計判断のみで完結、 v3 着手最初の commit に適する |
| **N-4 / N-5 SqlTokenizer 共有** | ホットパス外性能改善 + Page<T> COUNT 最適化 | `EquatableArray<SqlToken>` を `QueryMethodModel` に持ち回し。 SelectProjectionAnalyzer / ParameterBinder / SqlRewriter / SelectProjectionRewriter を共有化。 末尾 ORDER BY 検出と subquery wrap 時の除去 | N-2/N-3 完了後 | リファクタ単発 PR、 後段の動的 WHERE / Stored Proc 着手時の負債を先払い |
| **H-13** `netstandard2.0` / `net48` polyfill | .NET Framework 案件 / Unity / 旧 Xamarin への到達 | 生成コード側 (sandbox から呼ばれる側) を `netstandard2.0` でも動くよう `IAsyncEnumerable` polyfill (`Microsoft.Bcl.AsyncInterfaces`)、 `await using` フォールバック (`try { … } finally { … .Dispose(); }`)、 `IsExternalInit` shim を `Nullco.Abstractions` に同梱 | `Nullco.Abstractions` 先行 | Generator 自体は `netstandard2.0` 継続。 生成コード TFM を multi-target した瞬間ユーザー側で動くようになるため Reach 拡大効果が大きい |
| **H-12** `Nullco.Abstractions` 分離 | `Page<T>` 等の実行時型を消費者プロジェクトに公開、 ライブラリ作者が API 戻り値型として使用可能に | `Page<T>` / 将来の `INullcoTypeHandler<T>` interface / polyfill shim を `Nullco.Abstractions.dll` (netstandard2.0 single-target) として `dotnet new classlib` で新設。 既存 `Nullco` (Generator) が `Nullco.Abstractions` を NuGet 依存として参照、 ユーザーは自動取得 | H-13 と同 PR で着地 | Generator 出力が `Nullco.Generated.Page<T>` 等を参照する現行設計では「Repository を library で公開して上流から消費」が成立しない。 v3.1 SqlServer / PostgreSql で API 化したい組織からの需要に直結 |
| **H-7** `INullcoTypeHandler<T>` | enum narrowing (N-1 返済) + TextStored 拡張 (CSV / JSON / NodaTime Instant 等) を一手にカバー | `INullcoTypeHandler<T>` interface を `Nullco.Abstractions` に追加 (`DbType TargetDbType { get; }` / `void Set(DbParameter p, T value)` / `T Get(DbDataReader r, int ordinal)`)。 Generator は MetadataReference 探索で実装を発見し、 該当 T のパラメータ/Reader をハンドラ呼び出しに差し替える | H-12 (Abstractions 必須)、 H-13 (polyfill 経由で interface 配布) | enum underlying narrowing (N-1) を統合して返済できる。 SqlServer / PostgreSql で必要な dialect 固有型 (e.g., `NpgsqlPoint`) も同基盤で吸収 |

### v3.1 — Database Reach (= 「実 DB で動かせる Dialect 群」)

SqlServer / PostgreSql の本格対応で本番案件への到達範囲を最大化する波。 satellite NuGet 分離で本体配布サイズを抑制。

| 項目 | 狙い | 実装範囲 | 依存 | 優先度根拠 |
|---|---|---|---|---|
| **H-6 (本格)** `SqlServerDialect` | SQL Server 案件への到達 | OFFSET ... ROWS FETCH NEXT ... ROWS ONLY 構文 (N-7 で `IDialect.FormatLimitClause` 拡張)、 `@p` プレースホルダ、 `[...]` 識別子クォート、 `uniqueidentifier` Native、 `datetimeoffset` Native、 TVP は v3.5 候補 (SqlBulkCopy も同様) | v3.0 H-7、 N-7 | エンタープライズ案件で最大需要 |
| **H-6 (本格)** `PostgreSqlDialect` | PostgreSQL 案件への到達 | `$1` / `:name` 両プレースホルダ (Npgsql の慣習に合わせる)、 `"..."` 識別子クォート、 `uuid` Native、 `timestamptz` Native、 配列型 (`text[]` ↔ `string[]`)、 JSONB / RETURNING / COPY は v3.5 候補 | 同上 | OSS / 中規模スタートアップで需要拡大中 |
| **H-5** satellite NuGet 分離 | 本体配布サイズ抑制 + Dialect の独立リリースサイクル | `Nullco.Dialect.SqlServer.dll` / `Nullco.Dialect.PostgreSql.dll` を `dotnet new classlib` で新設。 Generator は MetadataReference scanner (v3.0 H-7 で整備した共通基盤) で `[NullcoDialect("SqlServer")]` 属性付きクラスを発見 | H-6、 v3.0 H-7 の MetadataReference scanner | satellite 化しないと「Sqlite だけ使うユーザーが SqlServer Dialect の依存を引きずる」状態。 H-6 と同タイミング以外で分離する意味が薄い |
| **N-6** `TypeMapping.DbType` enum 化 | 型安全性向上 | string `"INTEGER"` から `System.Data.DbType.Int32` への移行。 dialect 固有 string (`"uniqueidentifier"`) は別フィールド `NativeTypeName` に分離 | H-6 と同 PR | SqlServer/PostgreSql 実装で `Native` storage が増えるタイミングで型不整合の温床が拡大するため、 同時着地が合理的 |

### v3.2 — Query DSL Completion (= 「動的 SQL / Stored Proc / Derivation 拡張」)

v2 で着地した Query Derivation / Auto-SELECT / Page<T> を補完し、 「SQL を書く量を減らす」フェーズの完成形に近づける波。

| 項目 | 狙い | 実装範囲 | 依存 | 優先度根拠 |
|---|---|---|---|---|
| **H-3 残** 動的 WHERE (`{{if}}`) | NULL 引数で句スキップ、 検索画面で常用 | `{{if name != null}} AND name = @name {{/if}}` 文法。 トークナイザに `{{` / `}}` を追加。 動的 ORDER BY (`{@orderBy}`) は v2 で済 | v3.0 N-4 (SqlTokenizer 共有)、 NULL017 (文法エラー) | Query Derivation でカバー不能な動的検索条件のニーズが高い |
| **Query Derivation 拡張** | 述語語彙の拡充で derivation だけで書ける範囲を拡大 | `Between` / `Like` / `In` / `IsNull` / `Not` / `Exists` 述語、 multi-key OrderBy (`OrderByCreatedAtDescThenByNameAsc`)、 `Page<T> FindByStatus(string status, int pageSize, int pageIndex)` (Page<T> × Derivation 連動)、 `Update` 動詞 (`UpdateEmailById(int id, string email)`) | N-8 (SplitPredicates Trie 化)、 v2 既存 Derivation 基盤 | v2 で着地した基盤の上に lego 的に積めるため低コスト、 ユーザー体感への寄与が大きい |
| **H-1 残** Stored Procedure | レガシー DB / 既存 SP 資産への対応 | `[NullcoStoredProcedure("sp_GetUser")]` 属性。 `CommandType.StoredProcedure` で発行。 OUT パラメータは `out` / `ref` 引数 or 戻り値 record で表現 (CTO 判断要、 E §3 参照)。 複数 result set は `(IReadOnlyList<A>, IReadOnlyList<B>)` Tuple 戻り対応 (B §JOIN 連動) | なし | エンタープライズ SQL Server 案件で需要、 v3.1 SqlServerDialect と同時期にあると訴求が強い |
| **JOIN ネスト (限定)** (v1 H-8 残) | 1-N 親-子コレクション詰め込み | `record Order(int Id, IReadOnlyList<OrderItem> Items)` で SELECT 結果から自動グルーピング。 親 PK でグルーピングし子コレクションに詰める | Stored Proc の複数 result set 対応と同基盤 | 単純な JOIN 取得ニーズに対応、 v3.2 で 「derivation + JOIN 限定対応」までを完成形とする |
| **NULL016 / NULL017** 新設 | 外部 SQL ファイル / 動的 WHERE 文法エラーの専用診断 | NULL016: `[NullcoQueryFile("missing.sql")]` ファイル未発見、 NULL017: `{{if}}` の閉じ忘れ / 不正な条件式 | 動的 WHERE 実装と同 PR | descriptor 追加で `AnalyzerReleases.Shipped.md` 更新は v3 で 1 回にまとめたい |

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
| **TVP / SqlBulkCopy** (v3.1 H-6 持ち越し) | SqlServer 大量 INSERT | `[NullcoBulkInsert]` 属性 or DataTable 引数自動検出 | v3.1 SqlServerDialect | 需要が出てから (典型的にバッチ処理案件) |
| **PostgreSql RETURNING / COPY** (v3.1 H-6 持ち越し) | PostgreSql INSERT/UPDATE の RETURNING 句、 COPY 経由バルク | `INSERT ... RETURNING id` を Scalar 戻りで自動受け、 COPY は `[NullcoCopyFrom]` 属性 | v3.1 PostgreSqlDialect | 同上 |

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

v3 着手時の CTO 判断が必要な事項。 v2 と同じく `[x]` で結果を記録する想定。

- [ ] **`INullcoTypeHandler<T>` の DI 注入方法**: 候補は (a) MetadataReference 探索 (Generator 時点で実装型を発見しシングルトン生成)、 (b) `Activator.CreateInstance<THandler>()` を生成コードに埋め込み (Repository ctor 引数で受ける案も)、 (c) `IServiceProvider` 引数を Repository に追加し DI 解決。 (a) はテストしやすいが循環参照リスク、 (c) は DI 必須でハードル高い
- [ ] **`Nullco.Abstractions` の Target Framework**: `netstandard2.0` single-target でほぼ確定だが、 `net6.0` / `net8.0` を multi-target して新しい BCL 型 (`DateOnly` / `TimeOnly` の native) を活用するか。 ただし multi-target すると polyfill が複雑化、 単一 TFM の方が D-6 と整合
- [ ] **SqlServerDialect の OFFSET 句方言**: SQL Server 2012+ の `OFFSET ... ROWS FETCH NEXT ... ROWS ONLY` を採用するか、 互換性重視で `TOP + ROW_NUMBER()` も併用するか。 SQL 2008 以下のサポートを切るかどうか
- [ ] **Stored Procedure の OUT 引数表現**: 候補は (a) `out` / `ref` C# 引数 (sync のみ動作、 async と相性悪)、 (b) 戻り値を anonymous tuple / record にまとめる (`(int result, string message) = await repo.SpFooAsync(input)`)、 (c) 専用 wrapper 型 (`StoredProcedureResult<TReturn>`)。 (b) が async 親和性高いが命名規約が必要
- [ ] **動的 WHERE の DSL 文法**: 候補は (a) MyBatis 風 `{{if name != null}} … {{/if}}`、 (b) C# 風 `#if name != null` (プリプロセッサ-like)、 (c) 独自記法。 (a) は v2 で `{@name}` 構造的 placeholder と相性、 `{{` / `}}` 衝突の心配少ない
- [ ] **H-13 polyfill の依存パッケージ選択**: `Microsoft.Bcl.AsyncInterfaces` (IAsyncEnumerable polyfill) は確定として、 `System.Memory` (Span/Memory) や `IsExternalInit` shim を自前 vs `Microsoft.Bcl.HashCode` / `PolySharp` どれにするか。 NuGet 依存数の最小化 vs メンテコストのトレードオフ
- [ ] **NULL012 の最終扱い**: deprecate (descriptor 削除) か、 再定義 (新 emit 条件) か。 v3.0 開始時点で `Unshipped.md` に記載することが先決
- [ ] **satellite NuGet の命名**: `Nullco.Dialect.SqlServer` / `Nullco.Dialect.PostgreSql` か、 `Nullco.SqlServer` / `Nullco.Postgres` か。 後者は短いが将来 (Dialect 以外の SqlServer 拡張) との衝突
- [ ] **`Custom:Namespace.Type` NamingConvention 採用可否**: D-5 (MetadataReference scanner 共通化) と同時着地なら採用容易、 v3.0 で見送れば v3.4 polish 行き
- [ ] **JOIN ネスト対応の範囲**: 1-N 親-子コレクションのみ (CTO 想定) か、 N-M / 任意 JOIN まで踏み込むか。 後者は v4 候補だが、 v3.2 で線引きを明確化する必要

---

## F. 推奨される最初の 1 PR (v3 着手時)

ロードマップ消化を始める最初の commit としては、 **N-2 / N-3 cleanup PR** が小さく独立しており、 後段の作業に影響を与えない (descriptor 整理のみ)。 続いて **N-4 / N-5 SqlTokenizer 共有 PR** で v2 持ち越し負債を 1 段返済し、 ここまでで v3.0 の半分が消化される。

その後 **`Nullco.Abstractions` 新設 PR** (H-12) を `dotnet new classlib` で起こし、 `Page<T>` を移動。 Generator 側の `using Nullco.Generated;` を `using Nullco.Abstractions;` に置換 (D-4 新原則の最初の適用)。 ここまでが「v3 の足場固め」として TDD で実施可能な最小単位。

H-13 polyfill (.NET Framework 到達) と H-7 (INullcoTypeHandler) は `Nullco.Abstractions` 配布が前提なので、 上記 3 PR の後に着手する。

---

## G. v3 完了時の目標像

v2 → v3 で何が変わるか、 ユーザーから見て何が便利になるか。

| 観点 | v2 | v3 |
|---|---|---|
| TFM 到達範囲 | `net8.0+` (生成コード) | `netstandard2.0` + `net48` + `net8.0+` (polyfill 経由) |
| 配布アセンブリ | `Nullco` 単体 | `Nullco` + `Nullco.Abstractions` + `Nullco.Dialect.SqlServer` + `Nullco.Dialect.PostgreSql` |
| Repository の公開 | 同一プロジェクト内で消費前提 | library に格納して上流プロジェクトから消費可能 (`Page<T>` 等が公開型) |
| 動作する DB | Sqlite (実用)、 SqlServer / PostgreSql (スタブのみ) | Sqlite + SqlServer + PostgreSql すべて本番稼働可能 |
| 型対応 | enum / Guid / DateOnly 等 4-storage で標準型のみ | + `INullcoTypeHandler<T>` でユーザー定義型 (NodaTime / Vogen Value Object 等) |
| enum underlying | int 固定 (overflow リスク) | long / byte / short / ushort 等 underlying narrowing 対応 |
| 動的 SQL | 動的 ORDER BY / LIMIT のみ | + 動的 WHERE (`{{if}}`) |
| Stored Procedure | 非対応 | `[NullcoStoredProcedure]` で OUT / 複数 result set 対応 |
| Query Derivation 述語 | 等価のみ | + Between / Like / In / IsNull / Not / Exists |
| Query Derivation 動詞 | Find / Get / Count / Delete | + Update |
| OrderBy | 単一キー | multi-key (`OrderByCreatedAtDescThenByNameAsc`) |
| Page<T> × Derivation | 別個 | 連動 (`Page<T> FindByStatus(…, pageSize, pageIndex)`) |
| JOIN | 非対応 (各 SQL 個別取得) | 1-N 親-子コレクション自動詰め込み |
| 観測性 | なし | OpenTelemetry Activity + `ILogger` + Metrics |
| 接続パターン | 単一接続メンバー | 名前付き接続 (`[NullcoConnection("read")]`) + `Func<DbConnection>` |
| トランザクション | DbTransaction? 引数のみ | + `BeginTransactionAsync` スコープ API (v3.4) |
| テスト基盤 | Sqlite in-memory only | + Testcontainers PostgreSql / SqlServer + BenchmarkDotNet |
| ドキュメント | 設計書のみ | + DocFX 生成 API ドキュメント + `dotnet new nullco-repo` テンプレート + CodeFix |
| Diagnostic | 13 件中 12 件発火 | 15 件以上 (NULL016 / NULL017 追加、 NULL012 最終確定) |

v3 完了時には **「.NET Framework 4.8 の Web Forms プロジェクトに導入し、 SqlServer に接続して `Page<T> FindActiveUsersByEmail(string email, int pageSize, int pageIndex)` が SQL ゼロで動き、 OpenTelemetry で SQL レイテンシが Datadog に出る」** という想定シナリオが成立する。 v2 の「単純 CRUD は SQL ゼロ」を保ちつつ、 稼働環境と観測手段が本番水準に揃う。

---

## Critical Files (v3 着手時点で新設/改変が見込まれるもの)

- src/Nullco.Abstractions/Nullco.Abstractions.csproj (新規、 v3.0 H-12) — `dotnet new classlib -f netstandard2.0`
- src/Nullco.Abstractions/Page.cs (移動、 v3.0 H-12) — v2 の `Page<T>` を移設
- src/Nullco.Abstractions/INullcoTypeHandler.cs (新規、 v3.0 H-7)
- src/Nullco.Abstractions/Polyfills/ (新規、 v3.0 H-13) — IsExternalInit / IAsyncEnumerable shim
- src/Nullco/Parsing/MetadataReferenceScanner.cs (新規、 v3.0 D-5) — TypeHandler / NamingConvention / Dialect 共通スキャナ
- src/Nullco/Parsing/SqlTokenizer.cs (改変、 v3.0 N-4/N-5) — `TokenizeOnce` キャッシュ + 末尾 ORDER BY 検出
- [src/Nullco.Dialect.SqlServer/](../../src/) (新規、 v3.1 H-5/H-6) — `dotnet new classlib`
- [src/Nullco.Dialect.PostgreSql/](../../src/) (新規、 v3.1 H-5/H-6)
- src/Nullco/Parsing/QueryDerivationParser.cs (改変、 v3.2) — Between/Like/In/IsNull/Not/Exists/Update + multi-key OrderBy
- src/Nullco/Parsing/DynamicWhereParser.cs (新規、 v3.2 H-3) — `{{if}}` 文法
- src/Nullco/Emit/StoredProcedureEmitter.cs (新規、 v3.2 H-1)
- src/Nullco/Emit/ActivityEmitter.cs (新規、 v3.3 H-11)
- tests/Nullco.IntegrationTests/SqlServer/ (新規、 v3.3 H-15)
- tests/Nullco.IntegrationTests/PostgreSql/ (新規、 v3.3 H-15)
- tests/Nullco.Benchmarks/ (新規、 v3.3 H-15)
- docfx.json (新規、 v3.3 H-16)
- templates/nullco-repo/ (新規、 v3.3 H-16)
