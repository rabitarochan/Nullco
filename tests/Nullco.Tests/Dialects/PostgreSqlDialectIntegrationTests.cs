namespace Nullco.Tests.Dialects;

public class PostgreSqlDialectIntegrationTests : GeneratorTestBase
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
    public void PostgreSqlDialect_emits_LIMIT_OFFSET_clause_in_Page_query()
    {
        // v3.1 PR#7: build_property.NullcoDialect = PostgreSql のとき、
        // Page<T> SELECT 側の CommandText は PostgreSql の LIMIT/OFFSET 形式で連結される。
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "PostgreSql",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(PageRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains(
            "\"LIMIT \" + __limit + \" OFFSET \" + __offset",
            generated);
        // SqlServer の OFFSET/FETCH 連結が紛れ込んでいないことを担保。
        Assert.DoesNotContain("ROWS FETCH NEXT", generated);
    }

    [Fact]
    public void PostgreSqlDialect_via_Postgres_alias_emits_LIMIT_OFFSET_clause()
    {
        // v3.1 PR#7 (CTO 軽微判断): 別名 "Postgres" も PostgreSqlDialect を解決し、 同じ emit を生成。
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Postgres",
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

    // derived query の derivation phase は SyntaxProvider 段階で実行されるため MSBuild プロパティ
     // (build_property.NullcoDialect) は届かない。 [NullcoDialect("…")] 属性経由で dialect を指定する。
    private const string DerivedQueryRepositorySource = """
        using System.Data.Common;
        using Nullco;

        namespace Sample;

        public class User
        {
            public int Id { get; init; }
            public string UserName { get; init; } = "";
        }

        [NullcoDialect("PostgreSql")]
        public partial class UserRepository
        {
            private DbConnection _connection = null!;

            public partial User? FindByUserName(string userName);
        }
        """;

    [Fact]
    public void PostgreSqlDialect_emits_colon_parameter_prefix_in_derived_query()
    {
        // v3.1 PR#7: method-name derived query で生成される CommandText の WHERE 句に
        // PostgreSql の ":name" placeholder が現れる (Default/SqlServer の "@name" ではない)。
        // v3.2 PR#12: column / table 名は PostgreSql の "double-quote" 形式で emit される。
        var (driver, _) = RunGeneratorWithDiagnostics(DerivedQueryRepositorySource);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        // WHERE 句に :userName placeholder (PostgreSql) が現れる。
        Assert.Contains(":userName", generated);
        // SqlServer / Default の "@userName" placeholder は出ない。
        Assert.DoesNotContain("@userName", generated);
    }

    // v3.2 PR#12: PostgreSql で derived query の column / table 名が "double-quote" 形式で emit され、
    // mixed-case identifier (UserName → user_name) が case-preserving に動く事を確認する。
    [Fact]
    public void PostgreSqlDialect_quotes_column_and_table_identifiers_in_derived_query()
    {
        var (driver, _) = RunGeneratorWithDiagnostics(DerivedQueryRepositorySource);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        // SELECT list / FROM / WHERE 句に "double-quote" 形式の identifier が出ること。
        // 生成された C# string literal 内では " が \" にエスケープされる。
        Assert.Contains("\\\"id\\\", \\\"user_name\\\"", generated);
        Assert.Contains("FROM \\\"user\\\"", generated);
        Assert.Contains("WHERE \\\"user_name\\\" = :userName", generated);
    }
}
