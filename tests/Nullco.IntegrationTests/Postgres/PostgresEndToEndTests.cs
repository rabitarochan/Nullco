using System;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using NpgsqlTypes;
using Nullco.IntegrationTests.Sample.Postgres;
using Xunit;

namespace Nullco.IntegrationTests.Postgres;

/// <summary>
/// v3.3 PR#18 H-15: PostgreSql 16 container 上で v3.0-v3.2 の主要機能を end-to-end 検証する。
/// <para>
/// 全テストは <see cref="SkippableFactAttribute"/> で wrap し、 Docker 不在環境では fixture が
/// SkipReason を立てて全テスト skip される。 fixture 共有のため <c>[Collection("Postgres")]</c>。
/// </para>
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Docker")]
public class PostgresEndToEndTests
{
    private readonly PostgresContainerFixture _fixture;

    public PostgresEndToEndTests(PostgresContainerFixture fixture) => _fixture = fixture;

    private void RequireDocker() => Skip.If(_fixture.SkipReason != null, _fixture.SkipReason);

    private async Task<NpgsqlConnection> OpenSeededAsync()
    {
        await _fixture.ResetAsync();
        var conn = await _fixture.OpenAsync();
        await using (var seed = conn.CreateCommand())
        {
            seed.CommandText = @"
INSERT INTO users (id, name, email) VALUES (1, 'alice', 'a@e.com'), (2, 'bob', NULL), (3, 'carol', 'c@e.com');
INSERT INTO articles (id, title, status, category) VALUES
    (1, 'alpha', 'Published', 'tech'),
    (2, 'bravo', 'Draft', 'tech'),
    (3, 'charlie', 'Published', 'life'),
    (4, 'delta', 'Published', 'tech'),
    (5, 'echo', 'Archived', 'life');
";
            await seed.ExecuteNonQueryAsync();
        }
        return conn;
    }

    // ----- 1. 基本 CRUD -----

    [SkippableFact]
    public async Task FindById_returns_single_row()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgUserRepository(conn);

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
        var repo = new PgUserRepository(conn);

        var users = repo.ListAll();

        Assert.Equal(3, users.Count);
        Assert.Null(users.Single(u => u.Id == 2).Email);
    }

    // v3.4 PR#24: PostgreSql INSERT ... RETURNING の実 DB 検証 (Sqlite end-to-end と並列)。
    [SkippableFact]
    public async Task InsertReturningId_returns_returned_id_not_rowcount()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgUserRepository(conn);

        var returned = repo.InsertReturningId(new PgUser(123, "yuki", "y@e.com"));
        Assert.Equal(123, returned);
        Assert.NotNull(repo.FindById(123));
    }

    [SkippableFact]
    public async Task InsertReturningRow_returns_full_entity()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgUserRepository(conn);

        var row = repo.InsertReturningRow(new PgUser(124, "rin", "r@e.com"));

        Assert.NotNull(row);
        Assert.Equal(124, row!.Id);
        Assert.Equal("rin", row.Name);
        Assert.Equal("r@e.com", row.Email);
    }

    [SkippableFact]
    public async Task Insert_Update_Delete_returns_expected_rowcounts()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgUserRepository(conn);

        var inserted = repo.Insert(new PgUser(99, "zoe", "z@e.com"));
        Assert.Equal(1, inserted);

        var updated = await repo.UpdateNameAsync(99, "zoey", CancellationToken.None);
        Assert.Equal(1, updated);
        Assert.Equal("zoey", repo.FindById(99)!.Name);

        var deleted = repo.Delete(99);
        Assert.Equal(1, deleted);
        Assert.Null(repo.FindById(99));
    }

    // ----- 2. Query Derivation 経路は SqlServer 側で網羅 (理由は PgArticleRepository コメント参照) -----
    // ----- 代わりに ここでは inline で PR#10 述語 / PR#11 OrderBy / Update / Page を検証 -----

    [SkippableFact]
    public async Task FindByIdBetween_returns_inclusive_range()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleRepository(conn);

        var rows = repo.FindByIdBetween(2, 4);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 2, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task FindByTitleLike_matches_pattern_with_user_supplied_wildcards()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleRepository(conn);

        var rows = repo.FindByTitleLike("%a%");

        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Contains("a", r.Title));
    }

    [SkippableFact]
    public async Task FindByStatusIn_uses_IN_clause_expansion_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleRepository(conn);

        var rows = repo.FindByStatusIn(new[] { "Published", "Draft" });

        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Contains(r.Status, new[] { "Published", "Draft" }));
    }

    [SkippableFact]
    public async Task PageByStatus_returns_total_and_items_using_postgres_LIMIT_OFFSET()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleRepository(conn);

        var page1 = repo.PageByStatus("Published", pageSize: 2, pageIndex: 0);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(1, page1.Items[0].Id);
        Assert.Equal(3, page1.Items[1].Id);

        var page2 = repo.PageByStatus("Published", pageSize: 2, pageIndex: 1);
        Assert.Single(page2.Items);
        Assert.Equal(4, page2.Items[0].Id);
    }

    [SkippableFact]
    public async Task UpdateStatusById_modifies_row_and_returns_rowcount()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleRepository(conn);

        var changed = repo.UpdateStatusById(2, "Published");

        Assert.Equal(1, changed);
        Assert.Equal("Published", repo.FindByIdAuto(2)!.Status);
    }

    // ----- 2-b. Query Derivation (v3.4 対称化、 ":" prefix dialect で実 DB 動作確認) -----
    //
    // PR#23 で SqlTokenizer の ":" / "$" / "::cast" 対応が入り、 Postgres dialect でも
    // derived methods が NLC005 false-positive 無しで動作するようになった。
    // SqlServer 既存 6 件と対称な derived テスト群を Postgres でも検証する。
    //
    // sample は <see cref="PgArticleDerivedRepository"/> に分離 (既存 inline と method 名衝突を避けるため)。

    [SkippableFact]
    public async Task Derived_FindById_uses_colon_prefix_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var row = repo.FindById(1);

        Assert.NotNull(row);
        Assert.Equal(1, row!.Id);
        Assert.Equal("alpha", row.Title);
    }

    [SkippableFact]
    public async Task Derived_FindByStatusOrderById_orders_single_key_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var rows = repo.FindByStatusOrderById("Published");

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 1, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task Derived_FindByStatusOrderByCategoryAscThenByIdDesc_orders_two_keys_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var rows = repo.FindByStatusOrderByCategoryAscThenByIdDesc("Published");

        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows[0].Id);  // life / 3
        Assert.Equal(4, rows[1].Id);  // tech / 4 (DESC)
        Assert.Equal(1, rows[2].Id);  // tech / 1
    }

    [SkippableFact]
    public async Task Derived_FindByIdBetween_returns_inclusive_range_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var rows = repo.FindByIdBetween(2, 4);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 2, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task Derived_FindByStatusIn_uses_IN_expansion_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var rows = repo.FindByStatusIn(new[] { "Published", "Draft" });

        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Contains(r.Status, new[] { "Published", "Draft" }));
    }

    [SkippableFact]
    public async Task Derived_FindByTitleStartsWith_wraps_pattern_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var rows = repo.FindByTitleStartsWith("a");

        Assert.Single(rows);
        Assert.Equal("alpha", rows[0].Title);
    }

    [SkippableFact]
    public async Task Derived_UpdateStatusById_modifies_row_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var changed = repo.UpdateStatusById(2, "Published");

        Assert.Equal(1, changed);
        // 再度 FindById で確認 (derived class の FindById)
        Assert.Equal("Published", repo.FindById(2)!.Status);
    }

    [SkippableFact]
    public async Task Derived_Page_FindByStatusOrderById_uses_postgres_LIMIT_OFFSET()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        // overload: Page<T> 版は (string, int, int) 引数で derivation parser が PageOfEntity を検出
        var page1 = repo.FindByStatusOrderById("Published", pageSize: 2, pageIndex: 0);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(1, page1.Items[0].Id);
        Assert.Equal(3, page1.Items[1].Id);

        var page2 = repo.FindByStatusOrderById("Published", pageSize: 2, pageIndex: 1);
        Assert.Single(page2.Items);
        Assert.Equal(4, page2.Items[0].Id);
    }

    // ----- 2-c. v3.4 追加: derived async (Task<T> + CancellationToken) カバレッジ -----
    //
    // Parser の "Async" suffix 不対応は SqlServer 側コメント参照。
    // PostgreSql ":" prefix dialect での async emit を実機検証する。

    [SkippableFact]
    public async Task Derived_FindById_async_returns_single_row_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var row = await repo.FindById(1, CancellationToken.None);

        Assert.NotNull(row);
        Assert.Equal(1, row!.Id);
        Assert.Equal("alpha", row.Title);
    }

    [SkippableFact]
    public async Task Derived_FindByStatusOrderById_async_returns_collection_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var rows = await repo.FindByStatusOrderById("Published", CancellationToken.None);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 1, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task Derived_UpdateStatusById_async_uses_ExecuteNonQueryAsync_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var changed = await repo.UpdateStatusById(2, "Published", CancellationToken.None);

        Assert.Equal(1, changed);
        Assert.Equal("Published", repo.FindById(2)!.Status);
    }

    [SkippableFact]
    public async Task Derived_CountByStatus_async_uses_ExecuteScalarAsync_on_postgres()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleDerivedRepository(conn);

        var count = await repo.CountByStatus("Published", CancellationToken.None);

        Assert.Equal(3, count);
    }

    // ----- 3. 動的 WHERE ({{if}}) -----

    [SkippableFact]
    public async Task Search_with_null_filter_skips_corresponding_WHERE_clause()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgUserRepository(conn);

        // both null → 全件 (3 件)
        var all = repo.Search(null, null);
        Assert.Equal(3, all.Count);

        // name 指定 → 1 件
        var byName = repo.Search("alice", null);
        Assert.Single(byName);
        Assert.Equal("alice", byName[0].Name);
    }

    // ----- 4. Stored Procedure (PG 11+ CALL + INOUT) -----

    [SkippableFact]
    public async Task StoredProcedure_INOUT_parameter_returns_count()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgStoredProcRepository(conn);

        // INOUT 引数を caller が用意して bind する ([NullcoOutput] の責務)
        var totalOut = new NpgsqlParameter("p_total", NpgsqlDbType.Integer)
        {
            Direction = ParameterDirection.InputOutput,
            Value = 0,
        };

        repo.CountByStatus("alice", totalOut);

        Assert.Equal(1, Convert.ToInt32(totalOut.Value));

        // wildcard で全件
        totalOut.Value = 0;
        repo.CountByStatus("*", totalOut);
        Assert.Equal(3, Convert.ToInt32(totalOut.Value));
    }

    // ----- 5. Observability (Activity 発火 + db.system = postgresql) -----

    [SkippableFact]
    public async Task Activity_db_system_tag_is_postgresql_for_NullcoDialect()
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
        var repo = new PgUserRepository(conn);

        _ = repo.Count();

        var act = activities.FirstOrDefault(a => a.OperationName == "PgUserRepository.Count");
        Assert.NotNull(act);
        Assert.Equal("postgresql", act!.GetTagItem("db.system"));
    }

    // ----- SQL の中の C# の式 -----

    [SkippableFact]
    public async Task Expressions_are_sent_as_parameters()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new PgArticleRepository(conn);

        Assert.Equal(new[] { 1, 4 }, repo.FindNext(" Published ", "tech", null).Select(a => a.Id));
        Assert.Equal(new[] { 4 }, repo.FindNext(" Published ", "tech", new[] { 1, 3 }).Select(a => a.Id));
        Assert.Empty(repo.FindNext("x' OR 1=1 --", "tech", null));
    }
}
