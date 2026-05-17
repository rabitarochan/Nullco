namespace Nullco.Tests.Dialects;

public class SqlServerDialectIntegrationTests : GeneratorTestBase
{
    private const string PageRepositorySource = """
        using System.Data.Common;
        using System.Collections.Generic;
        using Nullco;
        using Nullco.Abstractions;

        namespace Sample;

        public class User
        {
            public int Id { get; init; }
            public string UserName { get; init; } = "";
        }

        public partial class UserRepository
        {
            private DbConnection _connection = null!;

            [NullcoQuery("SELECT id, user_name FROM users ORDER BY id ASC")]
            public partial Page<User> Search(int pageSize, int pageIndex);
        }
        """;

    [Fact]
    public void SqlServerDialect_emits_OFFSET_FETCH_clause_in_Page_query()
    {
        // v3.1 PR#6: build_property.NullcoDialect = SqlServer のとき、
        // Page<T> SELECT 側の CommandText は SQL Server の OFFSET ... FETCH NEXT ... ROWS ONLY 形式で連結される。
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "SqlServer",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(PageRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains(
            "\"OFFSET \" + __offset + \" ROWS FETCH NEXT \" + __limit + \" ROWS ONLY\"",
            generated);
        // Sqlite の LIMIT/OFFSET 連結が紛れ込んでいないことを担保。
        Assert.DoesNotContain("\"LIMIT \" + __limit + \" OFFSET \" + __offset", generated);
    }

    [Fact]
    public void SqliteDialect_still_emits_LIMIT_OFFSET_clause_in_Page_query()
    {
        // Sqlite 経路の回帰防止: 既存 Page<T> emit が変わっていないことを担保。
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(PageRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains(
            "\"LIMIT \" + __limit + \" OFFSET \" + __offset",
            generated);
        Assert.DoesNotContain("ROWS FETCH NEXT", generated);
    }

    // v3.2 PR#12: SqlServer で derived query の column / table 名が [bracket] 形式で emit され、
    // mixed-case identifier (UserName → user_name) が動く事を確認する。
    private const string DerivedQueryRepositorySource = """
        using System.Data.Common;
        using Nullco;

        namespace Sample;

        public class User
        {
            public int Id { get; init; }
            public string UserName { get; init; } = "";
        }

        [NullcoDialect("SqlServer")]
        public partial class UserRepository
        {
            private DbConnection _connection = null!;

            public partial User? FindByUserName(string userName);
        }
        """;

    [Fact]
    public void SqlServerDialect_quotes_column_and_table_identifiers_in_derived_query()
    {
        var (driver, _) = RunGeneratorWithDiagnostics(DerivedQueryRepositorySource);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        // SqlServer は [bracket] quote。 SELECT list / FROM / WHERE 句で identifier が quote される。
        Assert.Contains("[id], [user_name]", generated);
        Assert.Contains("FROM [user]", generated);
        Assert.Contains("WHERE [user_name] = @userName", generated);
    }
}
