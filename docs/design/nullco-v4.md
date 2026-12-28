# Nullco v4 設計: Spring Data JDBC 相当の集約リポジトリ

## Context

v3 までの Nullco は「SQL を属性で書く」ことに集中し、 汎用 ORM を目指さないとしていた。 v4 では、 Spring Data JDBC を C# の Incremental Source Generator で実装するという方針に従い、 集約の永続化を加える。 既存の `[NullcoQuery]` 経路はそのまま残し、 同じ class に併用できる。

使い方は [docs/site/aggregates.md](../site/aggregates.md) を参照。

## A. 対応状況

| Spring Data JDBC の機能 | v3 まで | v4 |
|---|---|---|
| CrudRepository / PagingAndSortingRepository | なし | 契約 interface から実装を生成 (同期 / 非同期) |
| 1-1、 1-n (Set / List / Map)、 入れ子の関連 | なし | 対応 |
| `@Embedded`、 複合 ID、 `AggregateReference`、 `@Sequence` | なし | 対応 |
| `@Version`、 `Persistable` | なし | 対応 |
| 監査、 entity callback、 lifecycle event、 domain event | なし | `AggregateContext` |
| Query derivation | 等価、 Between、 Like、 In など | Spring の keyword と、 埋め込みの path、 Limit、 Slice、 Stream、 DTO と interface の projection、 lock |
| `@Query` / `@Modifying` | `[NullcoQuery]` | 集約の子まで読み込む。 更新系は `bool` も返せる |
| Query by Example、 `JdbcAggregateTemplate` の Criteria | なし | `Example<T>`、 `Criteria` / `AggregateQuery` |
| `@Transactional` | `DbTransaction` 引数 | `NullcoTransaction` |
| SpEL (`:#{…}`) | なし | `[NullcoQuery]` の `@(C# の式)`。 `{{if}}` の条件にも使える |
| `@Lock` | なし | `[NullcoLock]`、 `LockMode` |
| `JdbcCustomConversions` | `INullcoTypeHandler<T>` | 集約でも同じものを使う |

対応しないもの: 子テーブルの projection、 dynamic projection、 MyBatis 連携、 Liquibase の changeset 生成、 埋め込みの中の関連、 generic / 入れ子の repository class。

## B. 決定事項

| # | 決定 | 理由 |
|---|---|---|
| D-1 | SQL はコンパイル時に組み立てて定数として生成し、 実行時もその文字列をそのまま使う。 保存と読み込みの手順は Nullco.Abstractions の `AggregateOperations` に置く | 実行される SQL を生成コードで確認、 レビューできる。 手順は型に依存しないため、 生成量を抑えて共有する |
| D-2 | mapping は列ごとの getter / setter / codec の delegate と、 1 行を組み立てる関数 | 実行時にリフレクションを使わない |
| D-3 | 同期と非同期は `isAsync` flag を渡す 1 つの実装を共有する | 同じ手順を 2 回書かない |
| D-4 | 子は親をまとめて 1 query (400 件ごと) で読む | N+1 を避ける。 400 は SQL Server の parameter 上限 2100 に複合キーでも収まる値 |
| D-5 | UPDATE は子を全削除して再 INSERT する | Spring と同じ。 子の変更追跡が要らない |
| D-6 | 派生メソッドの引数は名前ではなく並び順で対応させる (集約 repository のみ) | Spring と同じ。 既存 repository は名前一致を優先したまま |
| D-7 | 1 集約の書き込みは、 外側の transaction が無ければ自前で開始する | 子の書き込みに失敗しても集約が壊れない |
| D-8 | `DateTimeOffset` は PostgreSQL では UTC に変換して保存する | `timestamptz` は offset を持たず、 Npgsql が UTC 以外を拒否する |
| D-9 | `DateOnly` / `TimeOnly` は SQLite 以外で driver の型変換に任せる。 Oracle だけは `DATE` と `INTERVAL DAY TO SECOND` に合わせて `DateTime` / `TimeSpan` で渡す | date 型の列に文字列を渡せない DB がある。 ODP.NET は `DateOnly` / `TimeOnly` を受け付けない |
| D-10 | `ORDER BY {@name}` の列の不一致は警告にとどめ、 SQL は止めない (NLC021 と logger) | entity に無い列や式での並べ替えも正しい使い方で、 列の一覧だけでは誤りと断定できない |
| D-11 | Oracle で行 lock と件数制限を併用するときは、 `ROWID IN (…)` の subquery で対象を選ぶ | Oracle は `FOR UPDATE` と `OFFSET` / `FETCH` を同じ SELECT に書けない |
| D-12 | 実行時に SQL を足すのは、 引数でしか決まらない部分だけにする。 `Sort` / `PageRequest` / `Limit` の並び順と件数、 IN 句の parameter の並び、 複数行 INSERT の行の繰り返し、 `null` を渡せる引数の `IS NULL`、 `Criteria` と Example、 `Aggregates` で lock を指定する読み込み | 形がコンパイル時に決まる SQL を実行時に組み立てない |
| D-13 | DB ごとの SQL の違いは `RelationalDialect` に書き、 generator と実行時の両方が同じ source を使う | 生成した SQL と実行時に足す部分の書き方がずれない |
| D-14 | parameter 名はプロパティ名または引数名から付ける。 Oracle では `p_` を前に付ける | 値と列の対応を SQL だけで読める。 Oracle は `:date` のような予約語を parameter 名に使えない |
| D-15 | 参照先の集約は自動で読まない。 `FindReferenced` / `FindMapById` で明示的にまとめて読み、 ループの中の `FindById` は NLC022 で警告する | 集約の境界を越える読み込みがいつ起きるかを、 コードで分かるようにする。 遅延読み込みは N+1 を見えなくする |
| D-16 | 子の INSERT は 1 文に複数行をまとめ、 parameter は 400 個までにする。 Oracle は `INSERT ALL` を使う | 5 つの DB で計測した。 2000 個では SQLite と SQL Server が SQL の解析に時間を取られて遅くなる。 netstandard2.0 では `DbBatch` を使えない |
| D-17 | ID を DB が採番する行、 ルートの UPDATE、 version のあるルートの DELETE は 1 件ずつ実行する | 採番された ID と行の対応を保証できない DB がある。 楽観ロックの競合を集約ごとに判定する |
| D-18 | 複数件の保存と削除では、 保存後と削除後の callback と event を、 まとめた書き込みがすべて終わってから呼ぶ | 子を書き終える前に、 保存済みと通知しない |
| D-19 | projection の interface は、 generator が private な record で実装する。 実装のないプロパティだけを列とし、 式の属性は設けない | proxy もリフレクションも要らない。 計算する値は C# の実装つきメンバーで書け、 使う列もコンパイル時に決まる |
| D-20 | null になりうる埋め込みを projection で読むときは、 埋め込みの全列を SELECT する | 選んだ列だけで判断すると、 集約では null でない埋め込みが null になることがある |
| D-21 | SpEL にあたる機能は、 `[NullcoQuery]` の SQL に `@(C# の式)` と書く。 結果は必ず parameter にし、 SQL には入れない | 新しい式言語を作らずに、 型までビルド時に検査できる。 SQL は定数のまま残り、 式からのインジェクションが起きない |
| D-22 | 式の型は、 メソッドに式を仮の本体として付けた構文木で調べる。 同じ file の式はまとめて調べる | 本体のない partial メソッドでは、 元の構文木のまま式だけを調べても引数が見えない |
| D-23 | 式は 1 回の呼び出しで 1 回だけ評価し、 `{{if}}` の中の値は条件が成り立つときだけ評価する | 件数と行の SQL で値がずれない。 `null` を条件で除いてから使える |

netstandard2.0 だけを対象とする方針 (ADR 001) は変えていない。 このため、 非同期メソッドでも transaction の開始と commit は同期 API を呼ぶ。

## C. テスト

`tests/Nullco.IntegrationTests/Aggregates` の同じテストを、 DB ごとの repository で実行する。

| DB | 実行方法 |
|---|---|
| SQLite | 常に実行 |
| PostgreSQL、 SQL Server、 Oracle | Docker、 または `NULLCO_TEST_POSTGRES` / `NULLCO_TEST_SQLSERVER` / `NULLCO_TEST_ORACLE` の接続文字列 |
| MySQL | `NULLCO_TEST_MYSQL` の接続文字列 |

接続先の DB のテーブルは、 テストごとに作り直される。 テスト専用の DB を指定すること。
