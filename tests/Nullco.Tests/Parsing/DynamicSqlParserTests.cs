using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

/// <summary>
/// v3.2 PR#13: 動的 WHERE DSL (MyBatis 風 {{if cond}}...{{/if}}) の parser テスト。
/// 条件式は単純比較 1 つのみ ('==', '!=', '>', '<', '>=', '<='),
/// 右辺リテラルは null / 整数 / 文字列 / 真偽。
/// </summary>
public class DynamicSqlParserTests
{
    // ---------- 基本 parse: テンプレート構造 ----------

    [Fact]
    public void Parse_returns_single_static_block_when_no_if_token()
    {
        var sql = "SELECT id FROM users WHERE id = @id";

        var template = DynamicSqlParser.Parse(sql);

        Assert.False(template.HasDynamicBlocks);
        Assert.Single(template.Blocks);
        Assert.Equal(DynamicBlockKind.Static, template.Blocks[0].Kind);
        Assert.Equal(sql, template.Blocks[0].Text);
    }

    [Fact]
    public void Parse_returns_empty_template_for_empty_input()
    {
        var template = DynamicSqlParser.Parse(string.Empty);

        Assert.False(template.HasDynamicBlocks);
        Assert.Empty(template.Blocks);
        Assert.False(template.HasParseError);
    }

    [Fact]
    public void Parse_extracts_single_if_block_with_static_prefix()
    {
        var sql = "SELECT 1 {{if name != null}} AND name = @name {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasDynamicBlocks);
        Assert.Equal(2, template.Blocks.Count);
        Assert.Equal(DynamicBlockKind.Static, template.Blocks[0].Kind);
        Assert.Equal("SELECT 1 ", template.Blocks[0].Text);
        Assert.Equal(DynamicBlockKind.If, template.Blocks[1].Kind);
        Assert.Equal(" AND name = @name ", template.Blocks[1].Text);
        Assert.Equal("name", template.Blocks[1].Condition!.Value.ParamName);
        Assert.Equal(DynamicComparisonOperator.NotEqual, template.Blocks[1].Condition!.Value.Operator);
        Assert.Equal(DynamicLiteralKind.Null, template.Blocks[1].Condition!.Value.LiteralKind);
    }

    [Fact]
    public void Parse_extracts_static_suffix_after_if_block()
    {
        var sql = "SELECT 1 {{if x != null}} A {{/if}} ORDER BY id";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasDynamicBlocks);
        Assert.Equal(3, template.Blocks.Count);
        Assert.Equal(DynamicBlockKind.Static, template.Blocks[2].Kind);
        Assert.Equal(" ORDER BY id", template.Blocks[2].Text);
    }

    [Fact]
    public void Parse_extracts_multiple_if_blocks()
    {
        var sql = "SELECT 1 WHERE 1=1 {{if name != null}} AND name = @name {{/if}} {{if status != null}} AND status = @status {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasDynamicBlocks);
        Assert.False(template.HasParseError);
        // Static, If, Static (single space), If
        Assert.Equal(4, template.Blocks.Count);
        Assert.Equal(DynamicBlockKind.If, template.Blocks[1].Kind);
        Assert.Equal("name", template.Blocks[1].Condition!.Value.ParamName);
        Assert.Equal(DynamicBlockKind.If, template.Blocks[3].Kind);
        Assert.Equal("status", template.Blocks[3].Condition!.Value.ParamName);
    }

    [Fact]
    public void Parse_handles_compact_form_with_no_spaces()
    {
        var sql = "{{if name!=null}}AND name = @name{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.Single(template.Blocks);
        Assert.Equal(DynamicBlockKind.If, template.Blocks[0].Kind);
        Assert.Equal("name", template.Blocks[0].Condition!.Value.ParamName);
        Assert.Equal(DynamicComparisonOperator.NotEqual, template.Blocks[0].Condition!.Value.Operator);
    }

    [Fact]
    public void Parse_handles_extra_whitespace_inside_braces()
    {
        var sql = "{{if   name   !=   null   }}AND name = @name{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.Single(template.Blocks);
        Assert.Equal(DynamicBlockKind.If, template.Blocks[0].Kind);
        Assert.Equal("name", template.Blocks[0].Condition!.Value.ParamName);
        Assert.Equal(DynamicComparisonOperator.NotEqual, template.Blocks[0].Condition!.Value.Operator);
    }

    [Fact]
    public void Parse_preserves_body_text_verbatim()
    {
        var sql = "{{if x != null}}\n  AND y = @y\n  AND z = @z\n{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.Single(template.Blocks);
        Assert.Equal("\n  AND y = @y\n  AND z = @z\n", template.Blocks[0].Text);
    }

    // ---------- 演算子 6 種 ----------

    [Fact]
    public void Parse_recognizes_equal_operator()
        => AssertOperator("==", DynamicComparisonOperator.Equal);

    [Fact]
    public void Parse_recognizes_not_equal_operator()
        => AssertOperator("!=", DynamicComparisonOperator.NotEqual);

    [Fact]
    public void Parse_recognizes_greater_than_operator()
        => AssertOperator(">", DynamicComparisonOperator.GreaterThan);

    [Fact]
    public void Parse_recognizes_less_than_operator()
        => AssertOperator("<", DynamicComparisonOperator.LessThan);

    [Fact]
    public void Parse_recognizes_greater_or_equal_operator()
        => AssertOperator(">=", DynamicComparisonOperator.GreaterOrEqual);

    [Fact]
    public void Parse_recognizes_less_or_equal_operator()
        => AssertOperator("<=", DynamicComparisonOperator.LessOrEqual);

    private static void AssertOperator(string op, DynamicComparisonOperator expected)
    {
        var sql = "{{if age " + op + " 0}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.Single(template.Blocks);
        Assert.Equal(expected, template.Blocks[0].Condition!.Value.Operator);
        Assert.Equal("age", template.Blocks[0].Condition!.Value.ParamName);
    }

    // ---------- リテラル 4 種 ----------

    [Fact]
    public void Parse_recognizes_null_literal()
    {
        var sql = "{{if x != null}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var c = template.Blocks[0].Condition!.Value;
        Assert.Equal(DynamicLiteralKind.Null, c.LiteralKind);
        Assert.Null(c.LiteralValue);
    }

    [Fact]
    public void Parse_recognizes_integer_literal()
    {
        var sql = "{{if age > 18}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var c = template.Blocks[0].Condition!.Value;
        Assert.Equal(DynamicLiteralKind.Integer, c.LiteralKind);
        Assert.Equal("18", c.LiteralValue);
    }

    [Fact]
    public void Parse_recognizes_integer_zero_literal()
    {
        var sql = "{{if count == 0}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var c = template.Blocks[0].Condition!.Value;
        Assert.Equal(DynamicLiteralKind.Integer, c.LiteralKind);
        Assert.Equal("0", c.LiteralValue);
    }

    [Fact]
    public void Parse_recognizes_string_literal()
    {
        var sql = "{{if status == \"active\"}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var c = template.Blocks[0].Condition!.Value;
        Assert.Equal(DynamicLiteralKind.String, c.LiteralKind);
        Assert.Equal("active", c.LiteralValue);
    }

    [Fact]
    public void Parse_recognizes_empty_string_literal()
    {
        var sql = "{{if status != \"\"}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var c = template.Blocks[0].Condition!.Value;
        Assert.Equal(DynamicLiteralKind.String, c.LiteralKind);
        Assert.Equal(string.Empty, c.LiteralValue);
    }

    [Fact]
    public void Parse_recognizes_true_literal()
    {
        var sql = "{{if flag == true}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var c = template.Blocks[0].Condition!.Value;
        Assert.Equal(DynamicLiteralKind.Boolean, c.LiteralKind);
        Assert.Equal("true", c.LiteralValue);
    }

    [Fact]
    public void Parse_recognizes_false_literal()
    {
        var sql = "{{if flag == false}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var c = template.Blocks[0].Condition!.Value;
        Assert.Equal(DynamicLiteralKind.Boolean, c.LiteralKind);
        Assert.Equal("false", c.LiteralValue);
    }

    // ---------- placeholder の抽出 ----------

    [Fact]
    public void Parse_collects_placeholders_inside_if_body()
    {
        var sql = "SELECT 1 {{if name != null}} AND name = @name AND alt = @nameAlt {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var phs = template.GetAllPlaceholderNames();
        Assert.Contains("name", phs);
        Assert.Contains("nameAlt", phs);
    }

    [Fact]
    public void Parse_collects_placeholders_in_static_and_if_blocks()
    {
        var sql = "SELECT 1 WHERE id = @id {{if name != null}} AND name = @name {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var phs = template.GetAllPlaceholderNames();
        Assert.Contains("id", phs);
        Assert.Contains("name", phs);
    }

    // ---------- parse エラー ----------

    [Fact]
    public void Parse_returns_error_when_if_is_not_closed()
    {
        var sql = "SELECT 1 {{if name != null}} AND name = @name";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasParseError);
        Assert.NotNull(template.ParseErrorMessage);
    }

    [Fact]
    public void Parse_returns_error_when_closing_without_opening()
    {
        var sql = "SELECT 1 {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Parse_returns_error_for_invalid_operator()
    {
        // ~~ is not a recognized operator
        var sql = "{{if name ~~ null}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Parse_returns_error_when_condition_lacks_operator()
    {
        var sql = "{{if name}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Parse_returns_error_when_condition_is_empty()
    {
        var sql = "{{if}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Parse_returns_error_when_literal_is_unparseable()
    {
        // foo is not a recognized literal (not null/integer/string/bool)
        var sql = "{{if name != foo}}X{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Parse_returns_error_for_nested_if_block()
    {
        var sql = "{{if a != null}}A {{if b != null}}B{{/if}} {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.True(template.HasParseError);
    }

    // ---------- structural placeholder との共存 (v2.2 {@name}) ----------

    [Fact]
    public void Parse_allows_structural_placeholder_inside_static_block()
    {
        var sql = "SELECT 1 ORDER BY {@orderBy} {{if name != null}} ... {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.False(template.HasParseError);
        Assert.True(template.HasDynamicBlocks);
        // First static block should include the {@orderBy} placeholder verbatim
        Assert.Equal("SELECT 1 ORDER BY {@orderBy} ", template.Blocks[0].Text);
    }

    // ---------- 各 if block の body は素直に保持 ----------

    [Fact]
    public void Parse_empty_if_body_is_allowed()
    {
        var sql = "{{if name != null}}{{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.False(template.HasParseError);
        Assert.Single(template.Blocks);
        Assert.Equal(DynamicBlockKind.If, template.Blocks[0].Kind);
        Assert.Equal(string.Empty, template.Blocks[0].Text);
    }

    // ---------- HasDynamic 判定 ----------

    [Fact]
    public void HasDynamic_returns_false_for_sql_without_double_braces()
    {
        Assert.False(DynamicSqlParser.ContainsDynamicSyntax("SELECT 1"));
    }

    [Fact]
    public void HasDynamic_returns_true_for_sql_with_if_token()
    {
        Assert.True(DynamicSqlParser.ContainsDynamicSyntax("X {{if a != null}} Y {{/if}}"));
    }

    [Fact]
    public void HasDynamic_returns_false_for_sql_with_single_braces_only()
    {
        // {@name} 構造的 placeholder は単中括弧、 動的 WHERE 判定対象外
        Assert.False(DynamicSqlParser.ContainsDynamicSyntax("SELECT * FROM users ORDER BY {@orderBy}"));
    }
}
