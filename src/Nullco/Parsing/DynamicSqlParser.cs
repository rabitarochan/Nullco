using System;
using System.Collections.Generic;

namespace Nullco.Parsing;

/// <summary>
/// v3.2 PR#13: 動的 WHERE DSL (MyBatis 風)。
/// 文法は <c>{{if &lt;simple-condition&gt;}} ... {{/if}}</c> のフラット構造のみ。
/// <c>&amp;&amp;</c>/<c>||</c>/否定/ネスト/<c>{{else}}</c> は v3.2 範囲外。
/// 条件式は <c>&lt;paramName&gt; &lt;op&gt; &lt;literal&gt;</c> 1 組のみ。
/// </summary>
internal enum DynamicBlockKind
{
    /// <summary>動的構文を含まない素の SQL 断片。</summary>
    Static,
    /// <summary><c>{{if cond}}...{{/if}}</c> ブロックの本体。</summary>
    If,
}

internal enum DynamicComparisonOperator
{
    Equal,
    NotEqual,
    GreaterThan,
    LessThan,
    GreaterOrEqual,
    LessOrEqual,
}

internal enum DynamicLiteralKind
{
    Null,
    Integer,
    String,
    Boolean,
}

/// <summary>
/// 動的 WHERE の単純比較条件 <c>paramName op literal</c>。
/// </summary>
internal readonly record struct DynamicCondition(
    string ParamName,
    DynamicComparisonOperator Operator,
    DynamicLiteralKind LiteralKind,
    string? LiteralValue);

internal readonly record struct DynamicSqlBlock(
    DynamicBlockKind Kind,
    string Text,
    DynamicCondition? Condition);

internal sealed class DynamicSqlTemplate
{
    public DynamicSqlTemplate(IReadOnlyList<DynamicSqlBlock> blocks, bool hasDynamicBlocks, string? parseErrorMessage)
    {
        Blocks = blocks;
        HasDynamicBlocks = hasDynamicBlocks;
        ParseErrorMessage = parseErrorMessage;
    }

    public IReadOnlyList<DynamicSqlBlock> Blocks { get; }
    public bool HasDynamicBlocks { get; }
    public bool HasParseError => ParseErrorMessage is not null;
    public string? ParseErrorMessage { get; }

    /// <summary>
    /// 動的 SQL 全体 (Static + If body) から SqlTokenizer 経由で <c>@name</c> 形式の placeholder を収集する。
    /// {{if}} ブロック内の placeholder も含まれるため、 ParameterBinder の NULL004/005 判定で
    /// 「動的 SQL を考慮した placeholder 集合」を作るために用いる。
    /// </summary>
    public IReadOnlyList<string> GetAllPlaceholderNames()
    {
        var result = new List<string>();
        for (var i = 0; i < Blocks.Count; i++)
        {
            var b = Blocks[i];
            if (string.IsNullOrEmpty(b.Text)) continue;
            foreach (var name in SqlTokenizer.ExtractPlaceholderNames(b.Text))
            {
                result.Add(name);
            }
        }
        return result;
    }

    public static DynamicSqlTemplate Empty { get; } = new(System.Array.Empty<DynamicSqlBlock>(), false, null);
}

internal static class DynamicSqlParser
{
    /// <summary>
    /// SQL 内に <c>{{</c> が出現するかで動的構文の有無を判定する (高速判定)。
    /// </summary>
    public static bool ContainsDynamicSyntax(string? sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return false;
        }
        return sql!.IndexOf("{{", StringComparison.Ordinal) >= 0;
    }

    public static DynamicSqlTemplate Parse(string? sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return DynamicSqlTemplate.Empty;
        }

        if (!ContainsDynamicSyntax(sql))
        {
            return new DynamicSqlTemplate(
                new[] { new DynamicSqlBlock(DynamicBlockKind.Static, sql!, null) },
                hasDynamicBlocks: false,
                parseErrorMessage: null);
        }

        var blocks = new List<DynamicSqlBlock>();
        var cursor = 0;
        var s = sql!;

        while (cursor < s.Length)
        {
            var openIdx = s.IndexOf("{{", cursor, StringComparison.Ordinal);
            if (openIdx < 0)
            {
                // 残りすべて static
                blocks.Add(new DynamicSqlBlock(DynamicBlockKind.Static, s.Substring(cursor), null));
                break;
            }

            // {{ の直前までを static として確定
            if (openIdx > cursor)
            {
                blocks.Add(new DynamicSqlBlock(DynamicBlockKind.Static, s.Substring(cursor, openIdx - cursor), null));
            }

            // {{ の直後を読む。 期待値: "if " ... "}}" / "/if}}"
            var afterOpen = openIdx + 2;
            var closeIdx = s.IndexOf("}}", afterOpen, StringComparison.Ordinal);
            if (closeIdx < 0)
            {
                return Error("unterminated '{{' tag at position " + openIdx);
            }
            var tagContent = s.Substring(afterOpen, closeIdx - afterOpen).Trim();

            if (tagContent.StartsWith("/", StringComparison.Ordinal))
            {
                // ペア外 {{/if}}
                return Error("unexpected closing tag '{{" + tagContent + "}}' at position " + openIdx);
            }

            if (!IsIfTag(tagContent, out var conditionText))
            {
                return Error("unrecognized tag '{{" + tagContent + "}}' at position " + openIdx);
            }

            var conditionParsed = TryParseCondition(conditionText);
            if (conditionParsed is null)
            {
                return Error("invalid condition '" + conditionText + "' at position " + openIdx);
            }

            // 本体: {{/if}} まで。 入れ子は禁止。 もし内側で更に {{ が現れたらエラー。
            var bodyStart = closeIdx + 2;
            var closingTagIdx = s.IndexOf("{{", bodyStart, StringComparison.Ordinal);
            if (closingTagIdx < 0)
            {
                return Error("'{{if}}' block opened at position " + openIdx + " is not closed");
            }

            // {{/if}} を確認
            var closingTagAfter = closingTagIdx + 2;
            var closingTagEnd = s.IndexOf("}}", closingTagAfter, StringComparison.Ordinal);
            if (closingTagEnd < 0)
            {
                return Error("unterminated closing '{{' tag at position " + closingTagIdx);
            }
            var closingContent = s.Substring(closingTagAfter, closingTagEnd - closingTagAfter).Trim();
            if (closingContent != "/if")
            {
                // ネストした {{if}} または unknown tag
                return Error("expected '{{/if}}' but found '{{" + closingContent + "}}' at position " + closingTagIdx);
            }

            var body = s.Substring(bodyStart, closingTagIdx - bodyStart);
            blocks.Add(new DynamicSqlBlock(DynamicBlockKind.If, body, conditionParsed));

            cursor = closingTagEnd + 2;
        }

        return new DynamicSqlTemplate(blocks, hasDynamicBlocks: AnyIfBlock(blocks), parseErrorMessage: null);
    }

    private static bool AnyIfBlock(List<DynamicSqlBlock> blocks)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].Kind == DynamicBlockKind.If) return true;
        }
        return false;
    }

    private static DynamicSqlTemplate Error(string message)
    {
        return new DynamicSqlTemplate(System.Array.Empty<DynamicSqlBlock>(), hasDynamicBlocks: false, parseErrorMessage: message);
    }

    private static bool IsIfTag(string content, out string conditionText)
    {
        // 形: "if <cond>"  または "if<cond>" の最低形
        if (content.Length < 2)
        {
            conditionText = string.Empty;
            return false;
        }
        if (content[0] != 'i' || content[1] != 'f')
        {
            conditionText = string.Empty;
            return false;
        }
        // "if" の後は空白 もしくは式直接 (例: "{{if name==null}}" → tag content = "if name==null")
        // ただし "if name" のように 'if' の次が空白なしの場合 IsIdentifierChar で判定
        if (content.Length == 2)
        {
            conditionText = string.Empty;
            return true; // "if" のみ → 後段で空 condition エラー
        }
        var c = content[2];
        if (char.IsWhiteSpace(c))
        {
            conditionText = content.Substring(2).Trim();
            return true;
        }
        // "if" の直後に空白なしの場合は識別子 ('ifname' 等)、 これは別の tag なので false
        conditionText = string.Empty;
        return false;
    }

    private static DynamicCondition? TryParseCondition(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        // 左辺 (identifier) を読む
        var i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        var idStart = i;
        while (i < text.Length && IsIdentChar(text[i], firstChar: i == idStart)) i++;
        if (i == idStart)
        {
            return null;
        }
        var paramName = text.Substring(idStart, i - idStart);
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;

        // 演算子を読む。 longest-match: ">=" "<=" "==" "!=" "<" ">"
        DynamicComparisonOperator op;
        if (StartsWithAt(text, i, "=="))
        {
            op = DynamicComparisonOperator.Equal;
            i += 2;
        }
        else if (StartsWithAt(text, i, "!="))
        {
            op = DynamicComparisonOperator.NotEqual;
            i += 2;
        }
        else if (StartsWithAt(text, i, ">="))
        {
            op = DynamicComparisonOperator.GreaterOrEqual;
            i += 2;
        }
        else if (StartsWithAt(text, i, "<="))
        {
            op = DynamicComparisonOperator.LessOrEqual;
            i += 2;
        }
        else if (StartsWithAt(text, i, ">"))
        {
            op = DynamicComparisonOperator.GreaterThan;
            i += 1;
        }
        else if (StartsWithAt(text, i, "<"))
        {
            op = DynamicComparisonOperator.LessThan;
            i += 1;
        }
        else
        {
            return null;
        }

        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        // 右辺リテラル
        if (i >= text.Length)
        {
            return null;
        }

        if (TryParseLiteral(text, ref i, out var literalKind, out var literalValue))
        {
            // 余白以外残っていたらエラー
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i != text.Length)
            {
                return null;
            }
            return new DynamicCondition(paramName, op, literalKind, literalValue);
        }
        return null;
    }

    private static bool TryParseLiteral(string text, ref int i, out DynamicLiteralKind kind, out string? value)
    {
        var c = text[i];
        // null / true / false
        if (char.IsLetter(c) || c == '_')
        {
            var start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            var word = text.Substring(start, i - start);
            if (word == "null") { kind = DynamicLiteralKind.Null; value = null; return true; }
            if (word == "true") { kind = DynamicLiteralKind.Boolean; value = "true"; return true; }
            if (word == "false") { kind = DynamicLiteralKind.Boolean; value = "false"; return true; }
            kind = DynamicLiteralKind.Null; value = null;
            return false;
        }
        // 整数 (符号付き)
        if (c == '-' || c == '+' || char.IsDigit(c))
        {
            var start = i;
            if (c == '-' || c == '+') i++;
            var digitStart = i;
            while (i < text.Length && char.IsDigit(text[i])) i++;
            if (i == digitStart)
            {
                kind = DynamicLiteralKind.Null; value = null;
                return false;
            }
            kind = DynamicLiteralKind.Integer;
            value = text.Substring(start, i - start);
            return true;
        }
        // 文字列リテラル "..."
        if (c == '"')
        {
            i++;
            var sb = new System.Text.StringBuilder();
            while (i < text.Length)
            {
                if (text[i] == '"')
                {
                    i++;
                    kind = DynamicLiteralKind.String;
                    value = sb.ToString();
                    return true;
                }
                // バックスラッシュエスケープは v3.2 非対応 (CTO 軽微判断: 文字列リテラルは生の文字列のみ)
                sb.Append(text[i]);
                i++;
            }
            kind = DynamicLiteralKind.Null; value = null;
            return false;
        }
        kind = DynamicLiteralKind.Null; value = null;
        return false;
    }

    private static bool StartsWithAt(string text, int i, string token)
    {
        if (i + token.Length > text.Length) return false;
        for (var k = 0; k < token.Length; k++)
        {
            if (text[i + k] != token[k]) return false;
        }
        return true;
    }

    private static bool IsIdentChar(char c, bool firstChar)
    {
        if (firstChar) return c == '_' || char.IsLetter(c);
        return c == '_' || char.IsLetterOrDigit(c);
    }
}

