using System;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Nullco.IntegrationTests.Sample.SqlServer;
using Xunit;

namespace Nullco.IntegrationTests.SqlServer;

/// <summary>
/// v3.3 PR#18 H-15: SqlServer 2022 container 上で v3.0-v3.2 の主要機能を end-to-end 検証する。
/// Postgres 側と対称な coverage に加え、 SqlServer dialect での Query Derivation 経路
/// (OFFSET/FETCH ベース Page&lt;T&gt;、 IN 展開、 StartsWith wrap 等) を検証する。
/// </summary>
[Collection("SqlServer")]
[Trait("Category", "Docker")]
public class SqlServerEndToEndTests
{
    private readonly SqlServerContainerFixture _fixture;

    public SqlServerEndToEndTests(SqlServerContainerFixture fixture) => _fixture = fixture;

    private void RequireDocker() => Skip.If(_fixture.SkipReason != null, _fixture.SkipReason);

    private async Task<SqlConnection> OpenSeededAsync()
    {
        await _fixture.ResetAsync();
        var conn = await _fixture.OpenAsync();
        await using (var seed = conn.CreateCommand())
        {
            seed.CommandText = @"
INSERT INTO users (id, name, email) VALUES (1, N'alice', N'a@e.com'), (2, N'bob', NULL), (3, N'carol', N'c@e.com');
INSERT INTO articles (id, title, status, category) VALUES
    (1, N'alpha', N'Published', N'tech'),
    (2, N'bravo', N'Draft', N'tech'),
    (3, N'charlie', N'Published', N'life'),
    (4, N'delta', N'Published', N'tech'),
    (5, N'echo', N'Archived', N'life');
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
        var repo = new MsUserRepository(conn);

        var user = repo.FindById(1);

        Assert.NotNull(user);
        Assert.Equal(1, user!.Id);
        Assert.Equal("alice", user.Name);
    }

    [SkippableFact]
    public async Task ListAll_returns_multiple_rows()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsUserRepository(conn);

        var users = repo.ListAll();

        Assert.Equal(3, users.Count);
        Assert.Null(users.Single(u => u.Id == 2).Email);
    }

    [SkippableFact]
    public async Task Insert_Update_Delete_returns_expected_rowcounts()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsUserRepository(conn);

        var inserted = repo.Insert(new MsUser(99, "zoe", "z@e.com"));
        Assert.Equal(1, inserted);

        var updated = await repo.UpdateNameAsync(99, "zoey", CancellationToken.None);
        Assert.Equal(1, updated);
        Assert.Equal("zoey", repo.FindById(99)!.Name);

        var deleted = repo.Delete(99);
        Assert.Equal(1, deleted);
        Assert.Null(repo.FindById(99));
    }

    // ----- 2. Query Derivation (SqlServer dialect = "@" prefix) -----

    // v3.4 追加 (Postgres / Oracle と対称化): 単純 equality derived
    [SkippableFact]
    public async Task Derived_FindById_returns_single_row_on_sqlserver()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var row = repo.FindById(1);

        Assert.NotNull(row);
        Assert.Equal(1, row!.Id);
        Assert.Equal("alpha", row.Title);
    }

    [SkippableFact]
    public async Task Derived_FindByIdBetween_returns_inclusive_range()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var rows = repo.FindByIdBetween(2, 4);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 2, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task Derived_FindByStatusIn_uses_IN_expansion_on_sqlserver()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var rows = repo.FindByStatusIn(new[] { "Published", "Draft" });

        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Contains(r.Status, new[] { "Published", "Draft" }));
    }

    [SkippableFact]
    public async Task Derived_FindByTitleStartsWith_wraps_pattern_on_sqlserver()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var rows = repo.FindByTitleStartsWith("a");

        Assert.Single(rows);
        Assert.Equal("alpha", rows[0].Title);
    }

    [SkippableFact]
    public async Task Derived_FindByStatusOrderByCategoryAscThenByIdDesc_orders_two_keys()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var rows = repo.FindByStatusOrderByCategoryAscThenByIdDesc("Published");

        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows[0].Id);  // life / 3
        Assert.Equal(4, rows[1].Id);  // tech / 4 (DESC)
        Assert.Equal(1, rows[2].Id);  // tech / 1
    }

    [SkippableFact]
    public async Task Derived_UpdateStatusById_modifies_row()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var changed = repo.UpdateStatusById(2, "Published");

        Assert.Equal(1, changed);
        Assert.Equal("Published", repo.FindByIdAuto(2)!.Status);
    }

    [SkippableFact]
    public async Task Derived_Page_FindByStatusOrderById_uses_OFFSET_FETCH()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        // SqlServer dialect は OFFSET ? ROWS FETCH NEXT ? ROWS ONLY を emit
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
    // QueryDerivationParser は async signature (Task<T> / ValueTask<T>) を unwrap して entity を解決し、
    // ReturnShapeAnalyzer の IsAsync フラグを介して MethodEmitter が "async partial" / "await using" /
    // "ExecuteXxxAsync(ct)" / "OpenAsync(ct)" / "ConfigureAwait(false)" を emit する。
    //
    // 重要 confirmation: method 名末尾の "Async" suffix は parser が剥がさず predicate 解析に流す
    // (sandbox 既存 FindByNameLikeAsync が NULL013 "no predicates parsed" を出す事で確認)。
    // 本テストでは sync 版と同名の overload に CancellationToken を加えて signature 区別する。

    [SkippableFact]
    public async Task Derived_FindById_async_returns_single_row_on_sqlserver()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var row = await repo.FindById(1, CancellationToken.None);

        Assert.NotNull(row);
        Assert.Equal(1, row!.Id);
        Assert.Equal("alpha", row.Title);
    }

    [SkippableFact]
    public async Task Derived_FindByStatusOrderById_async_returns_collection_on_sqlserver()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var rows = await repo.FindByStatusOrderById("Published", CancellationToken.None);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 1, 3, 4 }, rows.Select(r => r.Id).ToArray());
    }

    [SkippableFact]
    public async Task Derived_UpdateStatusById_async_uses_ExecuteNonQueryAsync_on_sqlserver()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var changed = await repo.UpdateStatusById(2, "Published", CancellationToken.None);

        Assert.Equal(1, changed);
        Assert.Equal("Published", repo.FindByIdAuto(2)!.Status);
    }

    [SkippableFact]
    public async Task Derived_CountByStatus_async_uses_ExecuteScalarAsync_on_sqlserver()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsArticleRepository(conn);

        var count = await repo.CountByStatus("Published", CancellationToken.None);

        Assert.Equal(3, count);
    }

    // ----- 3. 動的 WHERE -----

    [SkippableFact]
    public async Task Search_with_null_filter_skips_corresponding_WHERE_clause()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsUserRepository(conn);

        var all = repo.Search(null, null);
        Assert.Equal(3, all.Count);

        var byName = repo.Search("alice", null);
        Assert.Single(byName);
        Assert.Equal("alice", byName[0].Name);
    }

    // ----- 4. Stored Procedure (OUTPUT parameter) -----

    [SkippableFact]
    public async Task StoredProcedure_OUTPUT_parameter_returns_count()
    {
        RequireDocker();
        await using var conn = await OpenSeededAsync();
        var repo = new MsStoredProcRepository(conn);

        // OUTPUT 引数を caller が用意
        var totalOut = new SqlParameter("@totalOut", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output,
        };

        repo.CountByName("alice", totalOut);
        Assert.Equal(1, Convert.ToInt32(totalOut.Value));

        // wildcard で全件
        totalOut.Value = DBNull.Value;
        repo.CountByName("*", totalOut);
        Assert.Equal(3, Convert.ToInt32(totalOut.Value));
    }

    // ----- 5. Observability -----

    [SkippableFact]
    public async Task Activity_db_system_tag_is_mssql_for_NullcoDialect()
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
        var repo = new MsUserRepository(conn);

        _ = repo.Count();

        var act = activities.FirstOrDefault(a => a.OperationName == "MsUserRepository.Count");
        Assert.NotNull(act);
        Assert.Equal("mssql", act!.GetTagItem("db.system"));
    }
}
