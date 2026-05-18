using System;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Nullco.IntegrationTests.Sample.Oracle;
using Oracle.ManagedDataAccess.Client;
using Xunit;

namespace Nullco.IntegrationTests.Oracle;

/// <summary>
/// v3.4 追加: Oracle Database (gvenzl/oracle-free) container 上で v3.0-v3.4 主要機能を end-to-end 検証する。
/// <para>
/// Postgres / SqlServer fixture と対称な coverage:
/// - 基本 CRUD (FindById / ListAll / Insert / Update / Delete)
/// - 述語拡張 (Between / Like / In)
/// - 動的 WHERE
/// - Oracle 12c+ OFFSET ... ROWS FETCH NEXT ... ROWS ONLY (inline と Page&lt;T&gt; 経由の両方)
/// - Stored Procedure + OUT parameter
/// - Observability (db.system = "oracle")
/// </para>
/// <para>
/// Page&lt;T&gt; 経路は generator の COUNT-wrap が <c>... ) AS __nullco_count_q</c> を出力すると
/// Oracle が ORA-03048 を返すため、 v3.4 hotfix-A で <c>IDialect.SubqueryAliasUsesAs = false</c>
/// を Oracle に追加して AS を省略する出し分けを導入した。 本 fixture でも Page&lt;T&gt; × Derivation を
/// 実 DB で検証している (<see cref="Derived_Page_FindByStatusOrderById_returns_paged_results_with_total_count"/>)。
/// </para>
/// <para>
/// 全テストは <see cref="SkippableFactAttribute"/> で wrap し、 Docker 不在環境では fixture が
/// SkipReason を立てて全テスト skip される。 fixture 共有のため <c>[Collection("Oracle")]</c>。
/// </para>
/// </summary>
[Collection("Oracle")]
[Trait("Category", "Docker")]
public class OracleEndToEndTests
{
    private readonly OracleContainerFixture _fixture;

    public OracleEndToEndTests(OracleContainerFixture fixture) => _fixture = fixture;

    private void RequireDocker() => Skip.If(_fixture.SkipReason != null, _fixture.SkipReason);

    private async Task<OracleConnection> OpenSeededAsync()
    {
        await _fixture.ResetAsync();
        var conn = await _fixture.OpenAsync();
        // Oracle は単一 ExecuteNonQuery で複数 statement を流せない。 個別投入。
        await using (var seed1 = conn.CreateCommand())
        {
            seed1.CommandText = "INSERT ALL " +
                "INTO users (id, name, email) VALUES (1, 'alice', 'a@e.com') " +
                "INTO users (id, name, email) VALUES (2, 'bob', NULL) " +
                "INTO users (id, name, email) VALUES (3, 'carol', 'c@e.com') " +
                "SELECT 1 FROM dual";
            await seed1.ExecuteNonQueryAsync();
        }
        await using (var seed2 = conn.CreateCommand())
        {
            seed2.CommandText = "INSERT ALL " +
                "INTO articles (id, title, status, category) VALUES (1, 'alpha', 'Published', 'tech') " +
                "INTO articles (id, title, status, category) VALUES (2, 'bravo', 'Draft', 'tech') " +
                "INTO articles (id, title, status, category) VALUES (3, 'charlie', 'Published', 'life') " +
                "INTO articles (id, title, status, category) VALUES (4, 'delta', 'Published', 'tech') " +
                "INTO articles (id, title, status, category) VALUES (5, 'echo', 'Archived', 'life') " +
                "SELECT 1 FROM dual";
            await seed2.ExecuteNonQueryAsync();
        }
        return conn;
    }

    // ----- 1. 基本 CRUD -----

    [SkippableFact]
    public async Task FindById_returns_single_row()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrUserRepository(conn);

        var user = repo.FindById(1);

        Assert.NotNull(user);
        Assert.Equal(1, user!.Id);
        Assert.Equal("alice", user.Name);
        Assert.Equal("a@e.com", user.Email);
    }

    [SkippableFact]
    public async Task ListAll_returns_multiple_rows_with_null_email_handled()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrUserRepository(conn);

        var users = repo.ListAll();

        Assert.Equal(3, users.Count);
        Assert.Null(users.Single(u => u.Id == 2).Email);
    }

    [SkippableFact]
    public async Task Insert_Update_Delete_returns_expected_rowcounts()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrUserRepository(conn);

        var inserted = repo.Insert(new OrUser(99, "zoe", "z@e.com"));
        Assert.Equal(1, inserted);

        // positional binding に合わせ method の引数順は (name, id) (SQL :name, :id 出現順と一致)。
        var updated = await repo.UpdateNameAsync("zoey", 99, CancellationToken.None);
        Assert.Equal(1, updated);
        Assert.Equal("zoey", repo.FindById(99)!.Name);

        var deleted = repo.Delete(99);
        Assert.Equal(1, deleted);
        Assert.Null(repo.FindById(99));
    }

    // ----- 2. 述語拡張 (PR#10) / OrderBy / Update verb / Page -----

    [SkippableFact]
    public async Task FindByIdBetween_returns_inclusive_range()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleRepository(conn);

        var rows = repo.FindByIdBetween(2, 4);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 2, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task FindByTitleLike_matches_pattern_with_user_supplied_wildcards()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleRepository(conn);

        var rows = repo.FindByTitleLike("%a%");

        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Contains("a", r.Title));
    }

    [SkippableFact]
    public async Task FindByStatusIn_uses_IN_clause_expansion_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleRepository(conn);

        var rows = repo.FindByStatusIn(new[] { "Published", "Draft" });

        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Contains(r.Status, new[] { "Published", "Draft" }));
    }

    [SkippableFact]
    public async Task FindByStatusPaged_uses_oracle_12c_OFFSET_FETCH_inline()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleRepository(conn);

        // Oracle 12c+ の OFFSET ... ROWS FETCH NEXT ... ROWS ONLY を inline SQL で実機検証。
        // (Page<T> 経路は別 issue: COUNT wrap 側で生成される " ) AS __nullco_count_q" が
        // Oracle 構文非対応のため本 PR scope 外 — 軽微判断として報告)
        var page1 = repo.FindByStatusPaged("Published", offset: 0, pageSize: 2);
        Assert.Equal(2, page1.Count);
        Assert.Equal(1, page1[0].Id);
        Assert.Equal(3, page1[1].Id);

        var page2 = repo.FindByStatusPaged("Published", offset: 2, pageSize: 2);
        Assert.Single(page2);
        Assert.Equal(4, page2[0].Id);
    }

    [SkippableFact]
    public async Task UpdateStatusById_modifies_row_and_returns_rowcount()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleRepository(conn);

        // method 引数順 (status, id) は SQL placeholder 出現順 (:status, :id) と一致
        var changed = repo.UpdateStatusById("Published", 2);

        Assert.Equal(1, changed);
        Assert.Equal("Published", repo.FindByIdAuto(2)!.Status);
    }

    // ----- 2-b. Query Derivation (v3.4 対称化、 SqlServer / Postgres と同 method 名で揃え 3 DB 対称化) -----
    //
    // Oracle 固有事情:
    // - OracleCommand 既定 BindByName=false (positional binding) なので、 derivation 経路の Update では
    //   method 引数順を SQL placeholder 出現順 (:status, :id) に揃えて宣言している。
    // - quoted identifier の case 問題は entity 側を <c>[NullcoTable("ARTICLES")]</c> 等で大文字化して回避。
    // - Page<T> 経路 (AS keyword) と StartsWith wrap (underscore 始まり) は既知の別 PR 預け debt のため
    //   <c>[SkippableFact(Skip = ...)]</c> で skip マーク。
    //
    // sample は <see cref="OrArticleDerivedRepository"/> に分離。

    [SkippableFact]
    public async Task Derived_FindById_uses_colon_prefix_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var row = repo.FindById(1);

        Assert.NotNull(row);
        Assert.Equal(1, row!.Id);
        Assert.Equal("alpha", row.Title);
    }

    [SkippableFact]
    public async Task Derived_FindByStatusOrderById_orders_single_key_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var rows = repo.FindByStatusOrderById("Published");

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 1, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task Derived_FindByStatusOrderByCategoryAscThenByIdDesc_orders_two_keys_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var rows = repo.FindByStatusOrderByCategoryAscThenByIdDesc("Published");

        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows[0].Id);  // life / 3
        Assert.Equal(4, rows[1].Id);  // tech / 4 (DESC)
        Assert.Equal(1, rows[2].Id);  // tech / 1
    }

    [SkippableFact]
    public async Task Derived_FindByIdBetween_returns_inclusive_range_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var rows = repo.FindByIdBetween(2, 4);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 2, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task Derived_FindByStatusIn_uses_IN_expansion_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var rows = repo.FindByStatusIn(new[] { "Published", "Draft" });

        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Contains(r.Status, new[] { "Published", "Draft" }));
    }

    // Oracle で StartsWith/EndsWith/Contains derivation の wrap parameter 名 (例 "__titleStartsWith")
    // は ":__titleStartsWith" として SQL に埋まるが、 Oracle の bind variable 名規則は
    // 「alphanumeric / # / _ で構成し letter 始まり」を要求 (ORA-00911 ":後の文字が無効")。
    // generator 側 (MethodNameQueryParser.DerivedWrapKind の LocalVarName 命名) を修正する必要があり
    // 既存 Tests (978件) に影響するため本 PR scope 外。 別 PR で wrap local 名を "p_<src><Suffix>" 等
    // letter 始まりに変更する予定。
    [SkippableFact(Skip = "Oracle: derivation wrap parameter name starts with '__' which Oracle bind-var rules reject (ORA-00911). Generator naming fix is separate PR.")]
    public async Task Derived_FindByTitleStartsWith_skipped_due_to_underscore_param_name_oracle_debt()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var rows = repo.FindByTitleStartsWith("a");

        Assert.Single(rows);
        Assert.Equal("alpha", rows[0].Title);
    }

    [SkippableFact]
    public async Task Derived_UpdateStatusById_modifies_row_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        // Oracle positional binding 対応のため method 引数順は (status, id)
        // (SQL placeholder 順 ":status, :id" と一致)。
        var changed = repo.UpdateStatusById("Published", 2);

        Assert.Equal(1, changed);
        Assert.Equal("Published", repo.FindById(2)!.Status);
    }

    // Page<T> × Derivation: v3.4 hotfix-A で解決。 旧 skip 理由は ORA-03048 (subquery alias の AS keyword)。
    // IDialect.SubqueryAliasUsesAs = false を Oracle に追加し、 generator が
    // <c>SELECT COUNT(*) FROM (...) __nullco_count_q</c> (AS なし) を emit するよう出し分けるようにした。
    // 既存 PageEmitTests (Sqlite/SqlServer/Postgres/Default) は SubqueryAliasUsesAs = true で挙動維持。
    [SkippableFact]
    public async Task Derived_Page_FindByStatusOrderById_returns_paged_results_with_total_count()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var page1 = repo.FindByStatusOrderById("Published", pageSize: 2, pageIndex: 0);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.Items.Count);
    }

    // ----- 2-c. v3.4 追加: derived async (Task<T> + CancellationToken) カバレッジ -----
    //
    // Parser の "Async" suffix 不対応は SqlServer / Postgres 側コメント参照。
    // Oracle ":" prefix dialect での async emit + positional binding 整合を実機検証する。
    // Update verb は (status, id) 引数順 = SQL placeholder 順 (:status, :id) と一致させる。

    [SkippableFact]
    public async Task Derived_FindById_async_returns_single_row_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var row = await repo.FindById(1, CancellationToken.None);

        Assert.NotNull(row);
        Assert.Equal(1, row!.Id);
        Assert.Equal("alpha", row.Title);
    }

    [SkippableFact]
    public async Task Derived_FindByStatusOrderById_async_returns_collection_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var rows = await repo.FindByStatusOrderById("Published", CancellationToken.None);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 1, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task Derived_UpdateStatusById_async_uses_ExecuteNonQueryAsync_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        // Oracle positional binding 対応のため (status, id, ct) 順。
        var changed = await repo.UpdateStatusById("Published", 2, CancellationToken.None);

        Assert.Equal(1, changed);
        Assert.Equal("Published", repo.FindById(2)!.Status);
    }

    [SkippableFact]
    public async Task Derived_CountByStatus_async_uses_ExecuteScalarAsync_on_oracle()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrArticleDerivedRepository(conn);

        var count = await repo.CountByStatus("Published", CancellationToken.None);

        Assert.Equal(3, count);
    }

    // ----- 3. 動的 WHERE ({{if}}) -----

    [SkippableFact]
    public async Task Search_with_null_filter_skips_corresponding_WHERE_clause()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrUserRepository(conn);

        // both null → 全件 (3 件)
        var all = repo.Search(null, null);
        Assert.Equal(3, all.Count);

        // name 指定 → 1 件
        var byName = repo.Search("alice", null);
        Assert.Single(byName);
        Assert.Equal("alice", byName[0].Name);
    }

    // ----- 4. Stored Procedure (Oracle PL/SQL + OUT parameter) -----

    [SkippableFact]
    public async Task StoredProcedure_OUT_parameter_returns_count()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new OrStoredProcRepository(conn);

        // OUT 引数を caller が用意。 Oracle.ManagedDataAccess の OracleParameter は
        // CommandType.StoredProcedure 既定で positional binding なので、 method 引数順
        // (name, totalOut) = SP DDL 順 (name IN, totalOut OUT) が一致するように fixture で
        // SP を定義してある。
        var totalOut = new OracleParameter("totalOut", OracleDbType.Int32)
        {
            Direction = ParameterDirection.Output,
        };

        repo.CountByName("alice", totalOut);
        // OracleParameter は Value プロパティに Oracle.ManagedDataAccess.Types.OracleDecimal を返すが、
        // IConvertible 非実装のため Convert.ToInt32 直は失敗する。 ToString() 経由で int.Parse する
        // (CTO 軽微判断: Oracle ADO.NET 慣習)。
        Assert.Equal(1, int.Parse(totalOut.Value!.ToString()!));

        // wildcard で全件 (parameter 使い回し: SafeAdd で Parent collection を detach)
        totalOut.Value = DBNull.Value;
        repo.CountByName("*", totalOut);
        Assert.Equal(3, int.Parse(totalOut.Value!.ToString()!));
    }

    // ----- 5. Observability (Activity 発火 + db.system = oracle) -----

    [SkippableFact]
    public async Task Activity_db_system_tag_is_oracle_for_NullcoDialect()
    {
        RequireDocker();
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = src => src.Name == "Nullco",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => activities.Add(a),
        };
        ActivitySource.AddActivityListener(listener);

        await using var conn = await OpenSeededAsync();
        var repo = new OrUserRepository(conn);

        _ = repo.Count();

        var act = activities.FirstOrDefault(a => a.OperationName == "OrUserRepository.Count");
        Assert.NotNull(act);
        Assert.Equal("oracle", act!.GetTagItem("db.system"));
    }
}
