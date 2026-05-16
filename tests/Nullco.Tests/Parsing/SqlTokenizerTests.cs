using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class SqlTokenizerTests
{
    // ---------- Tokenize ----------

    [Fact]
    public void Tokenize_returns_empty_for_empty_input()
    {
        var tokens = SqlTokenizer.Tokenize(string.Empty);
        Assert.Empty(tokens);
    }

    [Fact]
    public void Tokenize_classifies_basic_segments()
    {
        var tokens = SqlTokenizer.Tokenize("SELECT @id FROM t -- tail");

        Assert.Contains(tokens, t => t.Kind == SqlTokenKind.Keyword && t.Text.Equals("SELECT", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(tokens, t => t.Kind == SqlTokenKind.Placeholder && t.Text == "@id");
        Assert.Contains(tokens, t => t.Kind == SqlTokenKind.LineComment);
    }

    // ---------- StartsWithSelect ----------

    [Fact]
    public void StartsWithSelect_returns_true_for_simple_select()
    {
        Assert.True(SqlTokenizer.StartsWithSelect("SELECT 1"));
    }

    [Fact]
    public void StartsWithSelect_returns_false_for_insert()
    {
        Assert.False(SqlTokenizer.StartsWithSelect("INSERT INTO t (a) VALUES (1)"));
    }

    [Fact]
    public void StartsWithSelect_returns_false_for_blank_or_null()
    {
        Assert.False(SqlTokenizer.StartsWithSelect(string.Empty));
        Assert.False(SqlTokenizer.StartsWithSelect("   \n\t  "));
    }

    [Fact]
    public void StartsWithSelect_skips_leading_line_comment()
    {
        var sql = "-- find user\nSELECT * FROM users";
        Assert.True(SqlTokenizer.StartsWithSelect(sql));
    }

    [Fact]
    public void StartsWithSelect_skips_leading_block_comment()
    {
        var sql = "/* find user */ SELECT * FROM users";
        Assert.True(SqlTokenizer.StartsWithSelect(sql));
    }

    [Fact]
    public void StartsWithSelect_returns_true_for_CTE_with_select()
    {
        var sql = "WITH cte AS (SELECT id FROM t) SELECT * FROM cte";
        Assert.True(SqlTokenizer.StartsWithSelect(sql));
    }

    [Fact]
    public void StartsWithSelect_returns_false_for_CTE_with_insert()
    {
        var sql = "WITH cte AS (SELECT id FROM t) INSERT INTO target SELECT * FROM cte";
        Assert.False(SqlTokenizer.StartsWithSelect(sql));
    }

    [Fact]
    public void StartsWithSelect_is_case_insensitive()
    {
        Assert.True(SqlTokenizer.StartsWithSelect("select 1"));
        Assert.True(SqlTokenizer.StartsWithSelect("With cte AS (select 1) Select * from cte"));
    }

    // ---------- ExtractPlaceholderNames ----------

    [Fact]
    public void ExtractPlaceholderNames_returns_empty_for_blank()
    {
        Assert.Empty(SqlTokenizer.ExtractPlaceholderNames(string.Empty));
    }

    [Fact]
    public void ExtractPlaceholderNames_returns_placeholders_in_order()
    {
        var sql = "SELECT * FROM t WHERE a = @aa AND b = @bb AND c = @cc";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "aa", "bb", "cc" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_returns_duplicates_in_appearance_order()
    {
        var sql = "SELECT @a, @b, @a";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "a", "b", "a" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_ignores_placeholders_in_string_literals()
    {
        var sql = "SELECT * FROM t WHERE label = '@notMe' AND id = @id";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "id" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_ignores_placeholders_in_line_comment()
    {
        var sql = "SELECT * FROM t -- WHERE id = @ignored\nWHERE id = @real";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "real" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_ignores_placeholders_in_block_comment()
    {
        var sql = "SELECT * /* a = @ignored */ FROM t WHERE id = @real";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "real" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_handles_escaped_quote_in_string_literal()
    {
        var sql = "SELECT * FROM t WHERE label = 'it''s @notMe' AND id = @id";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "id" }, names);
    }

    // ---------- FindInClauseExpansions ----------

    [Fact]
    public void FindInClauseExpansions_returns_empty_for_blank()
    {
        Assert.Empty(SqlTokenizer.FindInClauseExpansions(string.Empty));
    }

    [Fact]
    public void FindInClauseExpansions_returns_match_for_IN_paren_placeholder()
    {
        var sql = "SELECT * FROM t WHERE id IN (@ids)";

        var matches = SqlTokenizer.FindInClauseExpansions(sql);

        Assert.Single(matches);
        Assert.Equal("ids", matches[0].ParamName);
        Assert.Equal(sql.IndexOf("IN", System.StringComparison.Ordinal), matches[0].Position);
        Assert.Equal(sql.Length - matches[0].Position, matches[0].Length);
    }

    [Fact]
    public void FindInClauseExpansions_is_case_insensitive()
    {
        var sql = "select * from t where id in (@ids)";

        var matches = SqlTokenizer.FindInClauseExpansions(sql);

        Assert.Single(matches);
        Assert.Equal("ids", matches[0].ParamName);
    }

    [Fact]
    public void FindInClauseExpansions_handles_extra_whitespace()
    {
        var sql = "SELECT * FROM t WHERE id   IN  (   @ids   )";

        var matches = SqlTokenizer.FindInClauseExpansions(sql);

        Assert.Single(matches);
        Assert.Equal("ids", matches[0].ParamName);
    }

    [Fact]
    public void FindInClauseExpansions_finds_multiple()
    {
        var sql = "SELECT * FROM t WHERE id IN (@ids) OR name IN (@names)";

        var matches = SqlTokenizer.FindInClauseExpansions(sql);

        Assert.Equal(2, matches.Count);
        Assert.Equal("ids", matches[0].ParamName);
        Assert.Equal("names", matches[1].ParamName);
    }

    [Fact]
    public void FindInClauseExpansions_ignores_IN_in_string_literal()
    {
        var sql = "SELECT * FROM t WHERE label = 'IN (@nope)' AND id = @id";

        var matches = SqlTokenizer.FindInClauseExpansions(sql);

        Assert.Empty(matches);
    }

    [Fact]
    public void FindInClauseExpansions_ignores_IN_inside_word()
    {
        // JOIN should not be recognized as IN
        var sql = "SELECT * FROM a JOIN b ON a.id = b.id";

        var matches = SqlTokenizer.FindInClauseExpansions(sql);

        Assert.Empty(matches);
    }

    [Fact]
    public void FindInClauseExpansions_ignores_IN_with_subquery()
    {
        // IN (SELECT ...) は @placeholder ではないのでマッチ対象外
        var sql = "SELECT * FROM t WHERE id IN (SELECT id FROM other)";

        var matches = SqlTokenizer.FindInClauseExpansions(sql);

        Assert.Empty(matches);
    }

    // ---------- FindStructuralPlaceholders ----------

    [Fact]
    public void FindStructuralPlaceholders_returns_empty_for_input_without_braces()
    {
        var sql = "SELECT * FROM users WHERE id = @id";

        var matches = SqlTokenizer.FindStructuralPlaceholders(sql);

        Assert.Empty(matches);
    }

    [Fact]
    public void FindStructuralPlaceholders_returns_single_match_for_braced_at_name()
    {
        var sql = "SELECT * FROM users ORDER BY {@orderBy}";

        var matches = SqlTokenizer.FindStructuralPlaceholders(sql);

        Assert.Single(matches);
        Assert.Equal("orderBy", matches[0].Name);
        Assert.Equal(sql.IndexOf("{@", System.StringComparison.Ordinal), matches[0].Position);
        Assert.Equal("{@orderBy}".Length, matches[0].Length);
    }

    [Fact]
    public void FindStructuralPlaceholders_returns_multiple_matches_in_order()
    {
        var sql = "SELECT * FROM users ORDER BY {@orderBy} LIMIT {@top}";

        var matches = SqlTokenizer.FindStructuralPlaceholders(sql);

        Assert.Equal(2, matches.Count);
        Assert.Equal("orderBy", matches[0].Name);
        Assert.Equal("top", matches[1].Name);
        Assert.True(matches[0].Position < matches[1].Position);
    }

    [Fact]
    public void FindStructuralPlaceholders_ignores_braces_in_string_literal()
    {
        var sql = "SELECT * FROM t WHERE label = '{@notMe}' ORDER BY {@orderBy}";

        var matches = SqlTokenizer.FindStructuralPlaceholders(sql);

        Assert.Single(matches);
        Assert.Equal("orderBy", matches[0].Name);
    }

    [Fact]
    public void FindStructuralPlaceholders_ignores_regular_at_placeholders()
    {
        var sql = "SELECT * FROM users WHERE id = @id";

        var matches = SqlTokenizer.FindStructuralPlaceholders(sql);

        Assert.Empty(matches);
    }

    [Fact]
    public void FindStructuralPlaceholders_rejects_whitespace_inside_braces()
    {
        // v2.3 では空白入りは受け付けない (厳密に {@name} のみ)
        var sql = "SELECT * FROM users ORDER BY { @orderBy }";

        var matches = SqlTokenizer.FindStructuralPlaceholders(sql);

        Assert.Empty(matches);
    }

    [Fact]
    public void FindStructuralPlaceholders_does_not_match_unclosed_brace()
    {
        var sql = "SELECT * FROM users ORDER BY {@orderBy";

        var matches = SqlTokenizer.FindStructuralPlaceholders(sql);

        Assert.Empty(matches);
    }

    [Fact]
    public void FindStructuralPlaceholders_does_not_match_brace_without_at()
    {
        var sql = "SELECT * FROM users ORDER BY {orderBy}";

        var matches = SqlTokenizer.FindStructuralPlaceholders(sql);

        Assert.Empty(matches);
    }
}
