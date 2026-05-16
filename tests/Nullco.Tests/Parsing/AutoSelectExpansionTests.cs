using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class AutoSelectExpansionTests
{
    [Fact]
    public void ExpandSelectStar_returns_input_when_no_star()
    {
        var sql = "SELECT id, name FROM users WHERE id = @id";
        var expanded = SelectProjectionAnalyzer.ExpandSelectStar(sql, new[] { "id", "name", "email" });

        Assert.Equal(sql, expanded);
    }

    [Fact]
    public void ExpandSelectStar_replaces_single_asterisk_with_column_list()
    {
        var expanded = SelectProjectionAnalyzer.ExpandSelectStar(
            "SELECT * FROM users",
            new[] { "id", "name", "email" });

        Assert.Equal("SELECT id, name, email FROM users", expanded);
    }

    [Fact]
    public void ExpandSelectStar_preserves_FROM_and_WHERE()
    {
        var expanded = SelectProjectionAnalyzer.ExpandSelectStar(
            "SELECT * FROM users WHERE id = @id AND active = 1",
            new[] { "id", "name" });

        Assert.Equal("SELECT id, name FROM users WHERE id = @id AND active = 1", expanded);
    }

    [Fact]
    public void ExpandSelectStar_keeps_qualified_star_unchanged()
    {
        var sql = "SELECT t.* FROM users t";
        var expanded = SelectProjectionAnalyzer.ExpandSelectStar(sql, new[] { "id", "name" });

        // qualified star (t.*) は v2.3 では対象外。 SQL そのまま。
        Assert.Equal(sql, expanded);
    }

    [Fact]
    public void ExpandSelectStar_works_with_CTE()
    {
        // CTE 内の SELECT 1 は無視し、 最終 SELECT * のみを展開
        var sql = "WITH c AS (SELECT 1 AS x) SELECT * FROM users WHERE id = @id";
        var expanded = SelectProjectionAnalyzer.ExpandSelectStar(sql, new[] { "id", "name" });

        Assert.Equal("WITH c AS (SELECT 1 AS x) SELECT id, name FROM users WHERE id = @id", expanded);
    }

    [Fact]
    public void ExpandSelectStar_skips_inner_subquery_star()
    {
        // 最外の SELECT * のみ展開、 サブクエリ内の SELECT * は維持
        var sql = "SELECT * FROM (SELECT * FROM x) sub";
        var expanded = SelectProjectionAnalyzer.ExpandSelectStar(sql, new[] { "id", "name" });

        Assert.Equal("SELECT id, name FROM (SELECT * FROM x) sub", expanded);
    }

    [Fact]
    public void ExpandSelectStar_preserves_extra_whitespace_and_newlines()
    {
        // SELECT と FROM の間の空白 / 改行はそのまま (* の位置のみ置換)
        var sql = "SELECT\n    *\nFROM users\nWHERE id = @id";
        var expanded = SelectProjectionAnalyzer.ExpandSelectStar(sql, new[] { "id", "name" });

        Assert.Equal("SELECT\n    id, name\nFROM users\nWHERE id = @id", expanded);
    }

    [Fact]
    public void ExpandSelectStar_with_empty_columns_returns_input_unchanged()
    {
        var sql = "SELECT * FROM users";
        var expanded = SelectProjectionAnalyzer.ExpandSelectStar(sql, System.Array.Empty<string>());

        Assert.Equal(sql, expanded);
    }
}
