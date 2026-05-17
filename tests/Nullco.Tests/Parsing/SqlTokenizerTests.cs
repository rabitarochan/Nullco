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

    // ---------- v3.4 PR#23 Bug 2: PostgreSql/Oracle ":" prefix + numbered "$1" placeholders ----------

    [Fact]
    public void ExtractPlaceholderNames_recognizes_colon_prefix_placeholder()
    {
        // PostgreSql / Oracle named placeholder (":name")
        var sql = "SELECT * FROM t WHERE id = :id AND name = :name";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "id", "name" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_recognizes_dollar_named_placeholder()
    {
        // 一部のドライバが受理する "$name" 形式 (将来用、 認識のみ)
        var sql = "SELECT * FROM t WHERE id = $id";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "id" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_recognizes_dollar_numbered_placeholder()
    {
        // PostgreSql positional placeholder ($1, $2)。 v3.4 PR#23 では認識のみ、 利用は v3.5+
        var sql = "SELECT * FROM t WHERE id = $1 AND name = $2";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "1", "2" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_ignores_postgres_cast_double_colon()
    {
        // PostgreSql cast operator "::type" は placeholder ではない
        var sql = "SELECT id::text FROM t WHERE id = :id";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "id" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_ignores_cast_in_value_expression()
    {
        // cast 経由のリテラル: '42'::int4 → placeholder 0 件
        var sql = "SELECT '42'::int4 AS x FROM t";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Empty(names);
    }

    [Fact]
    public void ExtractPlaceholderNames_mixed_at_and_colon_prefixes()
    {
        // 万一同一 SQL に @ と : が混ざっていても両方拾える (regression safety)
        var sql = "SELECT * FROM t WHERE a = @a AND b = :b";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "a", "b" }, names);
    }

    [Fact]
    public void ExtractPlaceholderNames_ignores_colon_placeholder_in_string_literal()
    {
        var sql = "SELECT * FROM t WHERE label = ':notMe' AND id = :id";

        var names = SqlTokenizer.ExtractPlaceholderNames(sql);

        Assert.Equal(new[] { "id" }, names);
    }

    [Fact]
    public void Tokenize_classifies_colon_placeholder()
    {
        var tokens = SqlTokenizer.Tokenize("SELECT :id FROM t");

        Assert.Contains(tokens, t => t.Kind == SqlTokenKind.Placeholder && t.Text == ":id");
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

    // ---------- StripTrailingOrderBy ----------

    [Fact]
    public void StripTrailingOrderBy_returns_sql_unchanged_when_no_order_by()
    {
        var sql = "SELECT id, name FROM users";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal(sql, stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_removes_trailing_order_by_single_column()
    {
        var sql = "SELECT id, name FROM users ORDER BY id";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal("SELECT id, name FROM users", stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_removes_trailing_order_by_multiple_columns_with_asc_desc()
    {
        var sql = "SELECT id, name FROM users ORDER BY name ASC, id DESC";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal("SELECT id, name FROM users", stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_preserves_subquery_order_by()
    {
        // 内側 ORDER BY を末尾と誤認しない
        var sql = "SELECT * FROM t WHERE x IN (SELECT a FROM b ORDER BY c)";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal(sql, stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_preserves_cte_order_by()
    {
        // CTE 定義内側 ORDER BY も末尾扱いしない (本体 SELECT 末尾の ORDER BY のみ除去)
        var sql = "WITH cte AS (SELECT id FROM t ORDER BY id) SELECT * FROM cte";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal(sql, stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_removes_outer_order_by_in_cte_query()
    {
        // CTE 定義内の ORDER BY は保持し、 本体 SELECT 末尾の ORDER BY のみ除去
        var sql = "WITH cte AS (SELECT id FROM t) SELECT * FROM cte ORDER BY id";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal("WITH cte AS (SELECT id FROM t) SELECT * FROM cte", stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_preserves_trailing_semicolon_and_removes_order_by()
    {
        var sql = "SELECT id FROM users ORDER BY id;";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal("SELECT id FROM users", stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_handles_trailing_whitespace_and_comment()
    {
        var sql = "SELECT id FROM users ORDER BY id  -- trailing\n";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal("SELECT id FROM users", stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_is_case_insensitive()
    {
        var sql = "select id from users order by id";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal("select id from users", stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_ignores_order_by_in_string_literal()
    {
        var sql = "SELECT id, 'ORDER BY x' AS label FROM users";

        var stripped = SqlTokenizer.StripTrailingOrderBy(sql);

        Assert.Equal(sql, stripped);
    }

    [Fact]
    public void StripTrailingOrderBy_returns_empty_input_unchanged()
    {
        Assert.Equal(string.Empty, SqlTokenizer.StripTrailingOrderBy(string.Empty));
    }

    // ---------- v3.4 PR#24: ContainsReturning (PostgreSql `INSERT ... RETURNING` 検出) ----------

    [Fact]
    public void ContainsReturning_returns_false_for_blank_or_null()
    {
        Assert.False(SqlTokenizer.ContainsReturning(string.Empty));
        Assert.False(SqlTokenizer.ContainsReturning("   "));
    }

    [Fact]
    public void ContainsReturning_detects_simple_insert_returning_id()
    {
        var sql = "INSERT INTO users (name) VALUES (@name) RETURNING id";
        Assert.True(SqlTokenizer.ContainsReturning(sql));
    }

    [Fact]
    public void ContainsReturning_is_case_insensitive()
    {
        Assert.True(SqlTokenizer.ContainsReturning("INSERT INTO t (a) VALUES (@a) returning id"));
        Assert.True(SqlTokenizer.ContainsReturning("INSERT INTO t (a) VALUES (@a) Returning id"));
        Assert.True(SqlTokenizer.ContainsReturning("INSERT INTO t (a) VALUES (@a) RETURNING id"));
    }

    [Fact]
    public void ContainsReturning_returns_false_for_plain_insert_without_returning()
    {
        Assert.False(SqlTokenizer.ContainsReturning("INSERT INTO users (id, name) VALUES (1, 'bob')"));
    }

    [Fact]
    public void ContainsReturning_ignores_returning_inside_string_literal()
    {
        // 文字列リテラル内の RETURNING は SQL キーワードではない
        var sql = "INSERT INTO articles (title) VALUES ('hello RETURNING something')";
        Assert.False(SqlTokenizer.ContainsReturning(sql));
    }

    [Fact]
    public void ContainsReturning_ignores_returning_inside_line_comment()
    {
        var sql = "INSERT INTO t (a) VALUES (1) -- TODO: add RETURNING id\n";
        Assert.False(SqlTokenizer.ContainsReturning(sql));
    }

    [Fact]
    public void ContainsReturning_ignores_returning_inside_block_comment()
    {
        var sql = "INSERT INTO t (a) /* RETURNING id */ VALUES (1)";
        Assert.False(SqlTokenizer.ContainsReturning(sql));
    }

    [Fact]
    public void ContainsReturning_does_not_match_returning_as_substring()
    {
        // "RETURNINGFOO" のような部分文字列はキーワードとして識別されない
        Assert.False(SqlTokenizer.ContainsReturning("SELECT id FROM RETURNINGFOO"));
        Assert.False(SqlTokenizer.ContainsReturning("SELECT id FROM FOORETURNING"));
    }

    [Fact]
    public void ContainsReturning_detects_returning_when_used_as_identifier_too()
    {
        // テーブル / column 名が "returning" の場合でも true を返す (識別子も同じトークン)。
        // ただし呼び出し側 (MethodEmitter.IsRowCountScalar) は !StartsWithSelect && ContainsReturning で判定するため、
        // SELECT 始まりの文では NonQuery 経路に来ず、 影響しない。
        Assert.True(SqlTokenizer.ContainsReturning("SELECT id FROM returning"));
    }

    [Fact]
    public void ContainsReturning_supports_token_list_overload()
    {
        // N-4: cache 健全性のため tokens 受け版を提供
        var sql = "INSERT INTO users (name) VALUES (@name) RETURNING id";
        var tokens = SqlTokenizer.Tokenize(sql);
        Assert.True(SqlTokenizer.ContainsReturning(tokens));
    }

    [Fact]
    public void ContainsReturning_token_list_overload_returns_false_for_empty()
    {
        Assert.False(SqlTokenizer.ContainsReturning(System.Array.Empty<SqlToken>()));
    }
}
