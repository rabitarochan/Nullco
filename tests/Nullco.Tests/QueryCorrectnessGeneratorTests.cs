using Nullco.Parsing;

namespace Nullco.Tests;

/// <summary>書いた SQL とメソッド名が、 そのとおりの意味の SQL と引数になることを確認する。</summary>
public class QueryCorrectnessGeneratorTests : GeneratorTestBase
{
    [Theory]
    [InlineData("INSERT INTO t (a) VALUES (1)", false)]
    [InlineData("INSERT INTO t (a) VALUES (1);", false)]
    [InlineData("INSERT INTO t (a) VALUES (1); SELECT last_insert_rowid()", true)]
    [InlineData("INSERT INTO t (a) VALUES (1) SELECT SCOPE_IDENTITY()", true)]
    [InlineData("INSERT INTO t (a) SELECT a FROM s UNION ALL SELECT a FROM u", false)]
    [InlineData("INSERT INTO t (a) OUTPUT INSERTED.id VALUES (1)", true)]
    [InlineData("INSERT INTO t (a) OUTPUT INSERTED.id INTO @ids VALUES (1)", false)]
    [InlineData("INSERT INTO t (a) OUTPUT INSERTED.id INTO @ids VALUES (1); SELECT id FROM @ids", true)]
    [InlineData("INSERT INTO t (a) VALUES (1) RETURNING id", true)]
    [InlineData("INSERT INTO t (a) VALUES (1) RETURNING id INTO :id", false)]
    [InlineData("UPDATE t SET a = (SELECT MAX(a) FROM s)", false)]
    [InlineData("UPDATE t SET a = 1 SELECT 5", true)]
    [InlineData("WITH d AS (DELETE FROM t RETURNING a) INSERT INTO log SELECT a FROM d", false)]
    [InlineData("WITH d AS (DELETE FROM t RETURNING a) SELECT COUNT(*) FROM d", true)]
    [InlineData("WITH d AS (SELECT 1 AS a) UPDATE t SET a = 1", false)]
    [InlineData("VALUES (1)", true)]
    [InlineData("EXEC archive_rows", false)]
    public void Integer_result_is_the_row_count_only_when_no_rows_are_returned(string sql, bool returnsRows)
        => Assert.Equal(returnsRows, SqlTokenizer.ReturnsRows(SqlTokenizer.Tokenize(sql)));

    private static string Derive(string method, string? dialect = null, Dictionary<string, string>? properties = null)
    {
        var (result, diagnostics) = RunGeneratorWithDiagnostics($$"""
            #nullable enable
            using System.Collections.Generic;
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            namespace Sample;

            public sealed record UserItem(int Id, string FirstName, string? Email, int Age);

            {{(dialect is null ? string.Empty : "[NullcoDialect(\"" + dialect + "\")]")}}
            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial List<UserItem> FindAll();
                public partial {{method}};
            }
            """, properties);
        Assert.DoesNotContain(diagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        Assert.Empty(result.Diagnostics);
        return string.Join("\n", result.GeneratedTrees.Select(t => t.ToString()));
    }

    [Theory]
    [InlineData("FindByAgeAndIdBetween(int age, int low, int high)", "age = @age", "id BETWEEN @low AND @high")]
    [InlineData("FindByIdBetweenAndAge(int age, int low, int high)", "id BETWEEN @low AND @high", "age = @age")]
    [InlineData("FindByIdBetweenAndAgeBetween(int a, int b, int c, int d)", "id BETWEEN @a AND @b", "age BETWEEN @c AND @d")]
    [InlineData("FindByFirstNameOrFirstName(string firstName, string other)", "first_name = @firstName", "first_name = @other")]
    [InlineData("FindByAgeGreaterThanAndAgeLessThan(int min, int age)", "age > @min", "age < @age")]
    [InlineData("FindByAgeGreaterThanOrAgeLessThan(int age)", "age > @age", "age < @age")]
    [InlineData("FindByIdInAndAge(IReadOnlyList<int> ids, int age)", "id IN (", "age = @age")]
    public void Arguments_go_to_the_condition_they_belong_to(string method, string first, string second)
    {
        var code = Derive("List<UserItem> " + method);
        Assert.Contains(first, code);
        Assert.Contains(second, code);
    }

    [Fact]
    public void Update_value_is_not_used_as_a_condition()
        => Assert.Contains("WHERE id = @id", Derive("int UpdateAgeById(int id, int age)"));

    [Fact]
    public void Nullable_argument_is_compared_with_is_null()
    {
        var code = Derive("List<UserItem> FindByEmail(string? email)");
        Assert.Contains("if (email == null)", code);
        Assert.Contains("email IS NULL", code);
        Assert.DoesNotContain("IS NULL", Derive("List<UserItem> FindByFirstName(string firstName)"));
    }

    [Fact]
    public void Count_of_a_page_has_no_order_by_when_the_sql_is_conditional()
    {
        var code = Derive("Page<UserItem> FindByEmailOrderByAge(string? email, int pageSize, int pageIndex)", "SqlServer");
        Assert.Contains(".ToString(0, ", code);
        Assert.Matches(@"countLength = \w+\.Length;\s+\w+\.Append\(""\\nORDER BY", code);
    }

    [Fact]
    public void Like_escapes_brackets_only_on_sql_server()
    {
        const string method = "List<UserItem> FindByFirstNameContaining(string firstName)";
        Assert.Contains("EscapeLike(firstName, escapeBrackets: true)", Derive(method, "SqlServer"));
        Assert.Contains("EscapeLike(firstName)", Derive(method, "PostgreSql"));
    }

    [Fact]
    public void Dialect_from_msbuild_is_used_for_derived_sql()
    {
        const string method = "UserItem? FirstByFirstName(string firstName)";
        var sqlServer = Derive(method, properties: new() { ["build_property.NullcoDialect"] = "SqlServer" });
        Assert.Contains("[first_name] = @firstName", sqlServer);
        Assert.Contains("FETCH NEXT 1 ROWS ONLY", sqlServer);
        var oracle = Derive(method, properties: new() { ["build_property.NullcoDialect"] = "Oracle" });
        Assert.Contains("\"first_name\" = :firstName", oracle);
        Assert.Contains("FETCH FIRST 1 ROWS ONLY", oracle);
        // Repository の指定が優先
        Assert.Contains("LIMIT 1", Derive(method, "Sqlite", new() { ["build_property.NullcoDialect"] = "SqlServer" }));
    }

    [Fact]
    public void Naming_convention_applies_to_every_name_in_derived_sql()
    {
        var code = Derive("List<UserItem> FindByFirstNameOrderByFirstNameDesc(string firstName)", "Sqlite", new() { ["build_property.NullcoNamingConvention"] = "PascalCase" });
        Assert.Contains("FROM [UserItem]", code);
        Assert.Contains("WHERE [FirstName] = @firstName", code);
        Assert.Contains("ORDER BY [FirstName] DESC", code);
        Assert.DoesNotContain("first_name", code);
    }

    [Theory]
    [InlineData("SELECT * FROM a UNION SELECT * FROM b", "SELECT id, name FROM a UNION SELECT id, name FROM b")]
    [InlineData("SELECT * FROM a UNION SELECT id, name FROM b", null)]
    [InlineData("SELECT *, id * 2 AS twice FROM a", null)]
    [InlineData("SELECT * FROM a; SELECT * FROM b", "SELECT * FROM a; SELECT id, name FROM b")]
    [InlineData("WITH c AS (SELECT * FROM a) SELECT * FROM c", "WITH c AS (SELECT * FROM a) SELECT id, name FROM c")]
    public void Star_is_expanded_only_when_every_branch_can_be(string sql, string? expected)
        => Assert.Equal(expected ?? sql, SelectProjectionAnalyzer.ExpandSelectStar(sql, new[] { "id", "name" }));
}
