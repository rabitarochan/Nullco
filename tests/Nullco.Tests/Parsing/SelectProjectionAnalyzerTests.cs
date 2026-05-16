using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class SelectProjectionAnalyzerTests
{
    [Fact]
    public void Analyze_returns_select_star_when_projection_is_star()
    {
        var result = SelectProjectionAnalyzer.Analyze("SELECT * FROM t");

        Assert.True(result.IsSelectStar);
    }

    [Fact]
    public void Analyze_returns_single_column_for_simple_select()
    {
        var result = SelectProjectionAnalyzer.Analyze("SELECT id FROM t");

        Assert.False(result.IsSelectStar);
        Assert.Equal(new[] { "id" }, result.ColumnNames);
    }

    [Fact]
    public void Analyze_returns_multiple_columns()
    {
        var result = SelectProjectionAnalyzer.Analyze("SELECT id, name FROM t");

        Assert.False(result.IsSelectStar);
        Assert.Equal(new[] { "id", "name" }, result.ColumnNames);
    }

    [Fact]
    public void Analyze_strips_table_qualifier()
    {
        var result = SelectProjectionAnalyzer.Analyze("SELECT u.id, u.name FROM users u");

        Assert.False(result.IsSelectStar);
        Assert.Equal(new[] { "id", "name" }, result.ColumnNames);
    }

    [Fact]
    public void Analyze_uses_alias_when_present()
    {
        var result = SelectProjectionAnalyzer.Analyze("SELECT id AS user_id, name AS user_name FROM t");

        Assert.False(result.IsSelectStar);
        Assert.Equal(new[] { "user_id", "user_name" }, result.ColumnNames);
    }

    [Fact]
    public void Analyze_uses_implicit_alias()
    {
        // AS を省略した暗黙エイリアス: `SELECT id user_id` → エイリアス "user_id" を採用
        var result = SelectProjectionAnalyzer.Analyze("SELECT id user_id FROM t");

        Assert.False(result.IsSelectStar);
        Assert.Equal(new[] { "user_id" }, result.ColumnNames);
    }

    [Fact]
    public void Analyze_skips_unaliased_expression()
    {
        // alias 無しの式 (id + 1) は列名として扱えないので、 SELECT 句全体から無視。
        // 他列 (name) のみ返す。
        var result = SelectProjectionAnalyzer.Analyze("SELECT id + 1, name FROM t");

        Assert.False(result.IsSelectStar);
        Assert.Equal(new[] { "name" }, result.ColumnNames);
    }

    [Fact]
    public void Analyze_picks_alias_from_aggregate_expression()
    {
        var result = SelectProjectionAnalyzer.Analyze("SELECT COUNT(*) AS cnt FROM t");

        Assert.False(result.IsSelectStar);
        Assert.Equal(new[] { "cnt" }, result.ColumnNames);
    }

    [Fact]
    public void Analyze_handles_CTE_prefix_with_final_select()
    {
        // CTE 内の SELECT id は無視し、 最終 SELECT id, name のみを返す
        var sql = "WITH c AS (SELECT 1 AS x) SELECT id, name FROM t";
        var result = SelectProjectionAnalyzer.Analyze(sql);

        Assert.False(result.IsSelectStar);
        Assert.Equal(new[] { "id", "name" }, result.ColumnNames);
    }

    [Fact]
    public void Analyze_returns_empty_for_non_select_sql()
    {
        var result = SelectProjectionAnalyzer.Analyze("INSERT INTO t (a) VALUES (1)");

        Assert.False(result.IsSelectStar);
        Assert.Empty(result.ColumnNames);
    }

    [Fact]
    public void Analyze_returns_empty_for_empty_or_whitespace()
    {
        var blank = SelectProjectionAnalyzer.Analyze(string.Empty);
        Assert.False(blank.IsSelectStar);
        Assert.Empty(blank.ColumnNames);

        var ws = SelectProjectionAnalyzer.Analyze("   ");
        Assert.False(ws.IsSelectStar);
        Assert.Empty(ws.ColumnNames);
    }
}
