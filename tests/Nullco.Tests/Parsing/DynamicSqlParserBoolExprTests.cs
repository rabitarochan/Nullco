using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

/// <summary>
/// v3.4 PR#26: 動的 WHERE 拡張 — 複合条件 (&amp;&amp;/||/!/括弧) と {{else}} 分岐の parser テスト。
/// 演算子優先順位は C# 準拠 (! &gt; &amp;&amp; &gt; ||)。
/// ネスト ({{if}} 内 {{if}}) と {{elseif}} は v3.4 範囲外 (NULL017 で reject)。
/// </summary>
public class DynamicSqlParserBoolExprTests
{
    // ---------- BoolExpression: 単純比較 atom (backward compat) ----------

    [Fact]
    public void Single_comparison_produces_Comparison_BoolExpr()
    {
        var template = DynamicSqlParser.Parse("{{if name != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var expr = template.Blocks[0].BoolExpression;
        Assert.NotNull(expr);
        var cmp = Assert.IsType<BoolExprComparison>(expr);
        Assert.Equal("name", cmp.Condition.ParamName);
        Assert.Equal(DynamicComparisonOperator.NotEqual, cmp.Condition.Operator);
    }

    [Fact]
    public void Single_comparison_keeps_legacy_Condition_for_backward_compat()
    {
        // 既存 v3.2 経路は Block.Condition!.Value で参照しており、 互換維持が必要。
        var template = DynamicSqlParser.Parse("{{if age > 18}}X{{/if}}");

        Assert.NotNull(template.Blocks[0].Condition);
        Assert.Equal("age", template.Blocks[0].Condition!.Value.ParamName);
    }

    // ---------- ! (NOT) ----------

    [Fact]
    public void Not_unary_wraps_comparison()
    {
        var template = DynamicSqlParser.Parse("{{if !(name == null)}}X{{/if}}");

        Assert.False(template.HasParseError);
        var expr = template.Blocks[0].BoolExpression;
        var not = Assert.IsType<BoolExprNot>(expr);
        var grp = Assert.IsType<BoolExprGroup>(not.Operand);
        var cmp = Assert.IsType<BoolExprComparison>(grp.Inner);
        Assert.Equal("name", cmp.Condition.ParamName);
        Assert.Equal(DynamicComparisonOperator.Equal, cmp.Condition.Operator);
    }

    [Fact]
    public void Not_compound_with_legacy_Condition_returns_null()
    {
        // BoolExpression が単純 Comparison でない場合、 legacy Condition は null。
        var template = DynamicSqlParser.Parse("{{if !(name == null)}}X{{/if}}");

        Assert.Null(template.Blocks[0].Condition);
    }

    [Fact]
    public void Double_negation_nests_Not_inside_Not()
    {
        var template = DynamicSqlParser.Parse("{{if !!(flag == true)}}X{{/if}}");

        Assert.False(template.HasParseError);
        var outer = Assert.IsType<BoolExprNot>(template.Blocks[0].BoolExpression);
        var inner = Assert.IsType<BoolExprNot>(outer.Operand);
        Assert.IsType<BoolExprGroup>(inner.Operand);
    }

    [Fact]
    public void Not_without_parentheses_negates_following_comparison()
    {
        // 我々の文法では Unary := '!' Unary | Primary。 Primary は比較 atom か (...) のみ。
        // よって `!flag == true` は `!(flag == true)` と解釈される (識別子単独の真偽参照は v3.4 範囲外)。
        var template = DynamicSqlParser.Parse("{{if !flag == true}}X{{/if}}");

        Assert.False(template.HasParseError);
        var not = Assert.IsType<BoolExprNot>(template.Blocks[0].BoolExpression);
        var cmp = Assert.IsType<BoolExprComparison>(not.Operand);
        Assert.Equal("flag", cmp.Condition.ParamName);
        Assert.Equal(DynamicComparisonOperator.Equal, cmp.Condition.Operator);
        Assert.Equal(DynamicLiteralKind.Boolean, cmp.Condition.LiteralKind);
    }

    // ---------- && (AND) ----------

    [Fact]
    public void And_combines_two_comparisons()
    {
        var template = DynamicSqlParser.Parse("{{if name != null && age > 0}}X{{/if}}");

        Assert.False(template.HasParseError);
        var and = Assert.IsType<BoolExprAnd>(template.Blocks[0].BoolExpression);
        var left = Assert.IsType<BoolExprComparison>(and.Left);
        var right = Assert.IsType<BoolExprComparison>(and.Right);
        Assert.Equal("name", left.Condition.ParamName);
        Assert.Equal("age", right.Condition.ParamName);
    }

    [Fact]
    public void And_is_left_associative()
    {
        // a && b && c → ((a && b) && c)
        var template = DynamicSqlParser.Parse("{{if a != null && b != null && c != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var top = Assert.IsType<BoolExprAnd>(template.Blocks[0].BoolExpression);
        var leftAnd = Assert.IsType<BoolExprAnd>(top.Left);
        Assert.IsType<BoolExprComparison>(leftAnd.Left);
        Assert.IsType<BoolExprComparison>(leftAnd.Right);
        var rightCmp = Assert.IsType<BoolExprComparison>(top.Right);
        Assert.Equal("c", rightCmp.Condition.ParamName);
    }

    // ---------- || (OR) ----------

    [Fact]
    public void Or_combines_two_comparisons()
    {
        var template = DynamicSqlParser.Parse("{{if name != null || phone != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var or = Assert.IsType<BoolExprOr>(template.Blocks[0].BoolExpression);
        Assert.IsType<BoolExprComparison>(or.Left);
        Assert.IsType<BoolExprComparison>(or.Right);
    }

    [Fact]
    public void Or_is_left_associative()
    {
        var template = DynamicSqlParser.Parse("{{if a != null || b != null || c != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var top = Assert.IsType<BoolExprOr>(template.Blocks[0].BoolExpression);
        var leftOr = Assert.IsType<BoolExprOr>(top.Left);
        Assert.IsType<BoolExprComparison>(leftOr.Left);
        Assert.IsType<BoolExprComparison>(leftOr.Right);
    }

    // ---------- 優先順位 (! > && > ||) ----------

    [Fact]
    public void And_binds_tighter_than_Or()
    {
        // a || b && c → a || (b && c)
        var template = DynamicSqlParser.Parse("{{if a != null || b != null && c != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var top = Assert.IsType<BoolExprOr>(template.Blocks[0].BoolExpression);
        var leftCmp = Assert.IsType<BoolExprComparison>(top.Left);
        Assert.Equal("a", leftCmp.Condition.ParamName);
        var rightAnd = Assert.IsType<BoolExprAnd>(top.Right);
        Assert.Equal("b", Assert.IsType<BoolExprComparison>(rightAnd.Left).Condition.ParamName);
        Assert.Equal("c", Assert.IsType<BoolExprComparison>(rightAnd.Right).Condition.ParamName);
    }

    [Fact]
    public void And_at_left_of_Or_groups_correctly()
    {
        // a && b || c → (a && b) || c
        var template = DynamicSqlParser.Parse("{{if a != null && b != null || c != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var top = Assert.IsType<BoolExprOr>(template.Blocks[0].BoolExpression);
        var leftAnd = Assert.IsType<BoolExprAnd>(top.Left);
        Assert.IsType<BoolExprComparison>(leftAnd.Left);
        Assert.IsType<BoolExprComparison>(leftAnd.Right);
        Assert.IsType<BoolExprComparison>(top.Right);
    }

    [Fact]
    public void Not_binds_tighter_than_And()
    {
        // !a == null && b == null  — ただし v3.4 は ! の対象は ( group ) または 比較 atom のみ
        // ここは括弧で明示
        var template = DynamicSqlParser.Parse("{{if !(a == null) && b != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var top = Assert.IsType<BoolExprAnd>(template.Blocks[0].BoolExpression);
        Assert.IsType<BoolExprNot>(top.Left);
        Assert.IsType<BoolExprComparison>(top.Right);
    }

    // ---------- 括弧 ----------

    [Fact]
    public void Parentheses_override_precedence()
    {
        // (a || b) && c
        var template = DynamicSqlParser.Parse("{{if (a != null || b != null) && c != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var top = Assert.IsType<BoolExprAnd>(template.Blocks[0].BoolExpression);
        var grp = Assert.IsType<BoolExprGroup>(top.Left);
        Assert.IsType<BoolExprOr>(grp.Inner);
        Assert.IsType<BoolExprComparison>(top.Right);
    }

    [Fact]
    public void Nested_parentheses_are_supported()
    {
        var template = DynamicSqlParser.Parse("{{if ((a != null))}}X{{/if}}");

        Assert.False(template.HasParseError);
        var g1 = Assert.IsType<BoolExprGroup>(template.Blocks[0].BoolExpression);
        var g2 = Assert.IsType<BoolExprGroup>(g1.Inner);
        Assert.IsType<BoolExprComparison>(g2.Inner);
    }

    [Fact]
    public void Not_of_parenthesized_compound()
    {
        // !(a && b) || c
        var template = DynamicSqlParser.Parse("{{if !(a != null && b != null) || c != null}}X{{/if}}");

        Assert.False(template.HasParseError);
        var top = Assert.IsType<BoolExprOr>(template.Blocks[0].BoolExpression);
        var not = Assert.IsType<BoolExprNot>(top.Left);
        var grp = Assert.IsType<BoolExprGroup>(not.Operand);
        Assert.IsType<BoolExprAnd>(grp.Inner);
        Assert.IsType<BoolExprComparison>(top.Right);
    }

    // ---------- parse エラー ----------

    [Fact]
    public void Unbalanced_open_paren_errors()
    {
        var template = DynamicSqlParser.Parse("{{if (a != null && b != null}}X{{/if}}");

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Unbalanced_close_paren_errors()
    {
        var template = DynamicSqlParser.Parse("{{if a != null)}}X{{/if}}");

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void And_without_right_operand_errors()
    {
        var template = DynamicSqlParser.Parse("{{if a != null &&}}X{{/if}}");

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Or_without_right_operand_errors()
    {
        var template = DynamicSqlParser.Parse("{{if a != null ||}}X{{/if}}");

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Lone_Not_with_no_operand_errors()
    {
        var template = DynamicSqlParser.Parse("{{if !}}X{{/if}}");

        Assert.True(template.HasParseError);
    }

    // ---------- {{else}} 分岐 ----------

    [Fact]
    public void Else_branch_splits_body_into_then_and_else()
    {
        var sql = "{{if name != null}} AND name = @name {{else}} AND name IS NULL {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.False(template.HasParseError);
        Assert.Single(template.Blocks);
        var b = template.Blocks[0];
        Assert.Equal(DynamicBlockKind.If, b.Kind);
        Assert.Equal(" AND name = @name ", b.Text);
        Assert.Equal(" AND name IS NULL ", b.ElseText);
    }

    [Fact]
    public void If_without_else_keeps_ElseText_null()
    {
        var template = DynamicSqlParser.Parse("{{if name != null}}AND name = @name{{/if}}");

        Assert.False(template.HasParseError);
        Assert.Null(template.Blocks[0].ElseText);
    }

    [Fact]
    public void Empty_then_with_nonempty_else_is_allowed()
    {
        var template = DynamicSqlParser.Parse("{{if a != null}}{{else}}ZZ{{/if}}");

        Assert.False(template.HasParseError);
        Assert.Equal(string.Empty, template.Blocks[0].Text);
        Assert.Equal("ZZ", template.Blocks[0].ElseText);
    }

    [Fact]
    public void Empty_else_with_nonempty_then_is_allowed()
    {
        var template = DynamicSqlParser.Parse("{{if a != null}}AA{{else}}{{/if}}");

        Assert.False(template.HasParseError);
        Assert.Equal("AA", template.Blocks[0].Text);
        Assert.Equal(string.Empty, template.Blocks[0].ElseText);
    }

    [Fact]
    public void Duplicate_else_emits_parse_error()
    {
        var template = DynamicSqlParser.Parse("{{if a != null}}A{{else}}B{{else}}C{{/if}}");

        Assert.True(template.HasParseError);
    }

    [Fact]
    public void Else_placeholder_collected_by_GetAllPlaceholderNames()
    {
        var sql = "{{if a != null}} AND a = @a {{else}} AND fallback = @b {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        var phs = template.GetAllPlaceholderNames();
        Assert.Contains("a", phs);
        Assert.Contains("b", phs);
    }

    [Fact]
    public void Else_with_compound_condition_parses()
    {
        var sql = "{{if a != null && b != null}} X {{else}} Y {{/if}}";

        var template = DynamicSqlParser.Parse(sql);

        Assert.False(template.HasParseError);
        Assert.IsType<BoolExprAnd>(template.Blocks[0].BoolExpression);
        Assert.Equal(" Y ", template.Blocks[0].ElseText);
    }

    [Fact]
    public void Standalone_else_without_if_errors()
    {
        var template = DynamicSqlParser.Parse("SELECT 1 {{else}} BAD {{/if}}");

        Assert.True(template.HasParseError);
    }
}
