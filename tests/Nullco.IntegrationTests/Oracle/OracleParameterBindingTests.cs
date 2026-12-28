using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Sample.Oracle;

namespace Nullco.IntegrationTests.Oracle;

/// <summary>引数の順序を、 SQL に現れる順とわざと変えてある。</summary>
[NullcoDialect("Oracle")]
public partial class OracleBindingRepository(DbConnection connection)
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("INSERT INTO articles (id, title, status, category) VALUES (:id, :title, :status, :category)")]
    public partial int Insert(string category, string status, string title, int id);

    [NullcoQuery("UPDATE articles SET title = :title, status = :status WHERE id = :id")]
    public partial Task<int> UpdateAsync(int id, string status, string title);

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE title = :word OR status = :word OR id = :id ORDER BY id")]
    public partial List<OrArticle> FindByWord(int id, string word);

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE id IN (:ids) AND status = :status AND category = :category")]
    public partial List<OrArticle> FindIn(string category, string status, IReadOnlyList<int> ids);

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE 1 = 1 {{if title != null}} AND title = :title {{/if}} {{if status != null}} AND status = :status {{/if}}")]
    public partial List<OrArticle> Search(string? status, string? title);

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE category = :category AND status = :status ORDER BY id")]
    public partial Page<OrArticle> FindPage(string status, string category, int pageSize, int pageIndex);

    [NullcoQuery("""
        SELECT id, title, status, category FROM articles
        WHERE status = @(status.Trim())
        {{if ids is { Count: > 0 }}} AND id IN (@(ids.Select(id => id + 1))) {{/if}}
        ORDER BY id
        """)]
    public partial List<OrArticle> FindNext(string status, IReadOnlyList<int>? ids);
}

[Collection("Oracle")]
[Trait("Category", "Docker")]
public sealed class OracleParameterBindingTests(OracleContainerFixture fixture)
{
    [SkippableFact]
    public async Task Parameters_are_bound_by_name()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        await fixture.ResetAsync();
        await using var connection = await fixture.OpenAsync();
        var repository = new OracleBindingRepository(connection);

        repository.Insert("c1", "s1", "t1", 1);
        repository.Insert("c2", "s2", "t2", 2);
        Assert.Equal(1, await repository.UpdateAsync(1, "s9", "t9"));
        var first = new OrArticle(1, "t9", "s9", "c1");
        var second = new OrArticle(2, "t2", "s2", "c2");

        Assert.Equal(new[] { first, second }, repository.FindByWord(1, "s2"));
        Assert.Equal(first, Assert.Single(repository.FindIn("c1", "s9", new[] { 1, 2 })));
        Assert.Equal(first, Assert.Single(repository.Search("s9", "t9")));
        Assert.Equal(second, Assert.Single(repository.Search("s2", null)));
        var page = repository.FindPage("s2", "c2", 10, 0);
        Assert.Equal((1, second), (page.TotalCount, page.Items.Single()));
        Assert.Equal(second, Assert.Single(repository.FindNext(" s2 ", new[] { 0, 1 })));
        Assert.Equal(second, Assert.Single(repository.FindNext(" s2 ", null)));
        Assert.Empty(repository.FindNext(" s2 ", new[] { 0 }));
    }
}
