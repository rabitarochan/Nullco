using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

/// <summary>
/// v3.4 PR#26: 動的 WHERE 拡張 (複合条件 + {{else}}) の Sqlite End-to-End テスト。
/// </summary>
public class DynamicWhereCompoundEndToEndTests
{
    private static async Task<SqliteConnection> OpenSeededAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL);";
            await ddl.ExecuteNonQueryAsync();
        }
        await using (var seed = conn.CreateCommand())
        {
            seed.CommandText = "INSERT INTO users (id, name, email) VALUES "
                             + "(1, 'alice', 'alice@example.com'), "
                             + "(2, 'bob',   'bob@example.com'), "
                             + "(3, 'carol', NULL), "
                             + "(4, 'dave',  NULL);";
            await seed.ExecuteNonQueryAsync();
        }
        return conn;
    }

    [Fact]
    public async Task And_compound_requires_both_filters_to_apply()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereCompoundRepository(conn);

        // どちらか欠けると AND は無効 → 全件
        var all = repo.SearchAndOnly(name: "alice", email: null);
        Assert.Equal(4, all.Count);

        // 両方そろうと AND が効く
        var hit = repo.SearchAndOnly(name: "alice", email: "alice@example.com");
        Assert.Single(hit);
        Assert.Equal(1, hit[0].Id);

        // 両方そろっても一致しなければ空
        var miss = repo.SearchAndOnly(name: "alice", email: "bob@example.com");
        Assert.Empty(miss);
    }

    [Fact]
    public async Task Or_compound_applies_when_any_filter_is_set()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereCompoundRepository(conn);

        // どちらか指定 → OR で 1 件以上
        var byName = repo.SearchOrOnly(name: "carol", email: null);
        Assert.Single(byName);
        Assert.Equal(3, byName[0].Id);

        // 両方 null → 全件
        var all = repo.SearchOrOnly(name: null, email: null);
        Assert.Equal(4, all.Count);
    }

    [Fact]
    public async Task Else_branch_used_when_condition_is_false()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereCompoundRepository(conn);

        // name 指定なし → else: email IS NULL のみヒット
        var elseHits = repo.SearchNameOrEmailIsNull(name: null);
        Assert.Equal(2, elseHits.Count);
        Assert.Equal(new[] { 3, 4 }, elseHits.ConvertAll(u => u.Id).ToArray());

        // name 指定あり → then: 名前一致
        var thenHits = repo.SearchNameOrEmailIsNull(name: "alice");
        Assert.Single(thenHits);
        Assert.Equal(1, thenHits[0].Id);
    }

    [Fact]
    public async Task Not_with_parentheses_negates_predicate()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereCompoundRepository(conn);

        // name == null は常に false (テーブル制約により name は NOT NULL) なので、
        // !(name == null) は cond 渡される値で評価される。
        var hit = repo.SearchNotNull(name: "bob");
        Assert.Single(hit);
        Assert.Equal(2, hit[0].Id);

        // name = null 渡し → !(null == null) → !true → false → if-block スキップ → 全件
        var all = repo.SearchNotNull(name: null);
        Assert.Equal(4, all.Count);
    }

    [Fact]
    public async Task Both_then_and_else_bindings_are_emitted_correctly()
    {
        await using var conn = await OpenSeededAsync();
        var repo = new DynamicWhereCompoundRepository(conn);

        // name 指定 → then: name = @name で alice
        var thenHits = repo.SearchWithFallback(name: "alice", fallback: "unused");
        Assert.Single(thenHits);
        Assert.Equal(1, thenHits[0].Id);

        // name null → else: name = @fallback で carol
        var elseHits = repo.SearchWithFallback(name: null, fallback: "carol");
        Assert.Single(elseHits);
        Assert.Equal(3, elseHits[0].Id);
    }
}
