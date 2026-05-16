using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

public class QueryAuthoringIntegrationTests
{
    private static async Task<SqliteConnection> OpenArticlesAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var ddl = conn.CreateCommand();
        ddl.CommandText = """
            CREATE TABLE articles (
                id INTEGER PRIMARY KEY,
                title TEXT NOT NULL,
                status TEXT NOT NULL,
                category TEXT NOT NULL
            );
            """;
        await ddl.ExecuteNonQueryAsync();
        return conn;
    }

    private static void Seed(ArticleRepository repo)
    {
        repo.Insert(new Article(1, "alpha", "Published", "tech"));
        repo.Insert(new Article(2, "bravo", "Draft", "tech"));
        repo.Insert(new Article(3, "charlie", "Published", "life"));
        repo.Insert(new Article(4, "delta", "Published", "tech"));
        repo.Insert(new Article(5, "echo", "Archived", "life"));
    }

    private static async Task<SqliteConnection> OpenUsersAsync()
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
            seed.CommandText = "INSERT INTO users (id, name, email) VALUES (1, 'alice', 'alice@example.com'), (2, 'bob', NULL);";
            await seed.ExecuteNonQueryAsync();
        }
        return conn;
    }

    // --- v2.3-B: Auto-SELECT ---

    [Fact]
    public async Task AutoSELECT_expands_in_inline_query()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var found = repo.FindByIdAuto(3);

        Assert.NotNull(found);
        Assert.Equal(3, found!.Id);
        Assert.Equal("charlie", found.Title);
        Assert.Equal("Published", found.Status);
        Assert.Equal("life", found.Category);
    }

    // --- v2.3-C: 動的 ORDER BY ---

    [Fact]
    public async Task Dynamic_ORDER_BY_via_structural_placeholder()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var asc = repo.ListOrdered("title ASC");
        var desc = repo.ListOrdered("title DESC");

        Assert.Equal("alpha", asc[0].Title);
        Assert.Equal("echo", desc[0].Title);
    }

    // --- v2.3-D: Page<T> ---

    [Fact]
    public async Task Page_returns_items_and_total_count()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var page = repo.Search(pageSize: 2, pageIndex: 1);

        Assert.Equal(5, page.TotalCount);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(3, page.Items[0].Id);
        Assert.Equal(4, page.Items[1].Id);
        Assert.Equal(2, page.PageSize);
        Assert.Equal(1, page.PageIndex);
    }

    [Fact]
    public async Task Page_with_no_paging_args_returns_all_items()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var page = repo.SearchAll();

        Assert.Equal(5, page.TotalCount);
        Assert.Equal(5, page.Items.Count);
        Assert.Null(page.PageSize);
        Assert.Null(page.PageIndex);
    }

    // --- Debt 2: Page<T> + 動的 ORDER BY (structural fragment) end-to-end ---

    [Fact]
    public async Task Page_with_dynamic_ORDER_BY_works_end_to_end()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var asc = repo.SearchOrdered("title ASC", pageSize: 2, pageIndex: 0);
        var desc = repo.SearchOrdered("title DESC", pageSize: 2, pageIndex: 0);

        Assert.Equal(5, asc.TotalCount);
        Assert.Equal(2, asc.Items.Count);
        Assert.Equal("alpha", asc.Items[0].Title);
        Assert.Equal("bravo", asc.Items[1].Title);

        Assert.Equal(5, desc.TotalCount);
        Assert.Equal("echo", desc.Items[0].Title);
        Assert.Equal("delta", desc.Items[1].Title);
    }

    // --- Debt 2: Page<T> + IN clause expansion end-to-end ---

    [Fact]
    public async Task Page_with_IN_clause_expansion_works_end_to_end()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var page = repo.SearchInStatuses(new[] { "Published", "Draft" }, pageSize: 10, pageIndex: 0);

        Assert.Equal(4, page.TotalCount);
        Assert.Equal(4, page.Items.Count);
        Assert.All(page.Items, a => Assert.Contains(a.Status, new[] { "Published", "Draft" }));
    }

    // --- v2.3-E: Query Derivation ---

    [Fact]
    public async Task Derived_FindByEmail_returns_single_user()
    {
        await using var conn = await OpenUsersAsync();
        var repo = new DerivedUserRepository(conn);

        var found = repo.FindByEmail("alice@example.com");
        var miss = repo.FindByEmail("missing@example.com");

        Assert.NotNull(found);
        Assert.Equal(1, found!.Id);
        Assert.Equal("alice", found.Name);
        Assert.Null(miss);
    }

    [Fact]
    public async Task Derived_FindByStatusAndCategory_returns_filtered_list()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var rows = repo.FindByStatusAndCategory("Published", "tech");

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("Published", r.Status));
        Assert.All(rows, r => Assert.Equal("tech", r.Category));
    }

    [Fact]
    public async Task Derived_CountByStatus_returns_count()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        Assert.Equal(3, repo.CountByStatus("Published"));
        Assert.Equal(1, repo.CountByStatus("Draft"));
        Assert.Equal(0, repo.CountByStatus("Missing"));
    }

    [Fact]
    public async Task Derived_DeleteById_removes_row()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        Assert.Equal(1, repo.DeleteById(2));
        Assert.Null(repo.FindByIdAuto(2));
        Assert.Equal(0, repo.DeleteById(999));
    }

    [Fact]
    public async Task Derived_FindByStatusOrderByCreatedAtDesc_orders_correctly()
    {
        // Article has no CreatedAt; verify with OrderById Desc instead.
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var rows = repo.FindByStatusOrderByIdDesc("Published");

        Assert.Equal(3, rows.Count);
        Assert.Equal(4, rows[0].Id);
        Assert.Equal(3, rows[1].Id);
        Assert.Equal(1, rows[2].Id);
    }

    [Fact]
    public async Task Derived_Top2ByStatus_limits_results()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var rows = repo.Top2ByStatus("Published");

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("Published", r.Status));
    }

    [Fact]
    public async Task Derived_FirstByTitle_returns_one_or_null()
    {
        await using var conn = await OpenArticlesAsync();
        var repo = new ArticleRepository(conn);
        Seed(repo);

        var hit = repo.FirstByTitle("alpha");
        var miss = repo.FirstByTitle("missing");

        Assert.NotNull(hit);
        Assert.Equal(1, hit!.Id);
        Assert.Null(miss);
    }
}
