using System;
using System.Collections.Generic;

namespace Nullco.Parsing;

/// <summary>
/// v3.2 PR#13: 動的 WHERE DSL (MyBatis 風) parser。
/// v3.4 PR#26 拡張: 複合条件 (<c>&amp;&amp;</c>/<c>||</c>/<c>!</c>/括弧) と <c>{{else}}</c> 分岐をサポート。
/// 文法は <c>{{if &lt;bool-expr&gt;}} then [{{else}} else] {{/if}}</c> のフラット構造のみ。
/// ネスト ({{if}} 内 {{if}}) と {{elseif}} は v3.4 範囲外 (NLC017 で reject)。
/// 比較 atom の左辺は method parameter (scalar)、 右辺は null/int/string/bool literal 1 個。
/// </summary>
internal enum DynamicBlockKind
{
    /// <summary>動的構文を含まない素の SQL 断片。</summary>
    Static,
    /// <summary><c>{{if cond}}...[{{else}}...]{{/if}}</c> ブロックの本体。</summary>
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
/// v3.4 PR#26 以降は <see cref="BoolExpr"/> ツリーの末端 atom として保持される。
/// </summary>
internal readonly record struct DynamicCondition(
    string ParamName,
    DynamicComparisonOperator Operator,
    DynamicLiteralKind LiteralKind,
    string? LiteralValue);

/// <summary>
/// v3.4 PR#26: 動的 WHERE の boolean 式 AST 基底。
/// 派生: <see cref="BoolExprComparison"/>, <see cref="BoolExprNot"/>, <see cref="BoolExprAnd"/>,
/// <see cref="BoolExprOr"/>, <see cref="BoolExprGroup"/>。
/// </summary>
internal abstract class BoolExpr
{
    /// <summary>
    /// この AST に登場する全ての比較 atom (左辺 paramName) を列挙する。
    /// 重複は呼び出し側で除去すること。
    /// </summary>
    public IEnumerable<DynamicCondition> EnumerateComparisons()
    {
        return EnumerateComparisonsCore(this);
    }

    private static IEnumerable<DynamicCondition> EnumerateComparisonsCore(BoolExpr node)
    {
        switch (node)
        {
            case BoolExprComparison c:
                yield return c.Condition;
                break;
            case BoolExprNot n:
                foreach (var x in EnumerateComparisonsCore(n.Operand)) yield return x;
                break;
            case BoolExprGroup g:
                foreach (var x in EnumerateComparisonsCore(g.Inner)) yield return x;
                break;
            case BoolExprAnd a:
                foreach (var x in EnumerateComparisonsCore(a.Left)) yield return x;
                foreach (var x in EnumerateComparisonsCore(a.Right)) yield return x;
                break;
            case BoolExprOr o:
                foreach (var x in EnumerateComparisonsCore(o.Left)) yield return x;
                foreach (var x in EnumerateComparisonsCore(o.Right)) yield return x;
                break;
        }
    }
}

internal sealed class BoolExprComparison : BoolExpr
{
    public BoolExprComparison(DynamicCondition condition) { Condition = condition; }
    public DynamicCondition Condition { get; }
}

/// <summary>C# の式で書かれた条件。 生成コードでは、 先に評価して <see cref="Name"/> の local 変数に入れてある。</summary>
internal sealed class BoolExprNamed : BoolExpr
{
    public BoolExprNamed(string name) { Name = name; }
    public string Name { get; }
}

internal sealed class BoolExprNot : BoolExpr
{
    public BoolExprNot(BoolExpr operand) { Operand = operand; }
    public BoolExpr Operand { get; }
}

internal sealed class BoolExprAnd : BoolExpr
{
    public BoolExprAnd(BoolExpr left, BoolExpr right) { Left = left; Right = right; }
    public BoolExpr Left { get; }
    public BoolExpr Right { get; }
}

internal sealed class BoolExprOr : BoolExpr
{
    public BoolExprOr(BoolExpr left, BoolExpr right) { Left = left; Right = right; }
    public BoolExpr Left { get; }
    public BoolExpr Right { get; }
}

internal sealed class BoolExprGroup : BoolExpr
{
    public BoolExprGroup(BoolExpr inner) { Inner = inner; }
    public BoolExpr Inner { get; }
}

/// <summary>
/// 動的 SQL ブロック。 If ブロックの場合、 <see cref="BoolExpression"/> が条件式、
/// <see cref="Text"/> が then 本文、 <see cref="ElseText"/> が else 本文 (無ければ null)。
/// 後方互換のため、 BoolExpression が単純 Comparison の場合 <see cref="Condition"/> が DynamicCondition を返す。
/// </summary>
internal readonly record struct DynamicSqlBlock(
    DynamicBlockKind Kind,
    string Text,
    BoolExpr? BoolExpression,
    string? ElseText)
{
    /// <summary>
    /// v3.2 互換: BoolExpression が単純 Comparison のとき DynamicCondition を返す。
    /// 複合条件の場合は null (新規 v3.4 経路では <see cref="BoolExpression"/> を直接参照すべし)。
    /// </summary>
    public DynamicCondition? Condition =>
        BoolExpression is BoolExprComparison c ? c.Condition : null;
}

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
    /// 動的 SQL 全体 (Static + If then + If else) から SqlTokenizer 経由で <c>@name</c> 形式の placeholder を収集する。
    /// {{if}} ブロック内の placeholder も含まれるため、 ParameterBinder の NLC004/005 判定で
    /// 「動的 SQL を考慮した placeholder 集合」を作るために用いる。
    /// </summary>
    public IReadOnlyList<string> GetAllPlaceholderNames()
    {
        var result = new List<string>();
        for (var i = 0; i < Blocks.Count; i++)
        {
            var b = Blocks[i];
            if (!string.IsNullOrEmpty(b.Text))
            {
                foreach (var name in SqlTokenizer.ExtractPlaceholderNames(b.Text))
                {
                    result.Add(name);
                }
            }
            if (!string.IsNullOrEmpty(b.ElseText))
            {
                foreach (var name in SqlTokenizer.ExtractPlaceholderNames(b.ElseText!))
                {
                    result.Add(name);
                }
            }
        }
        return result;
    }

    public static DynamicSqlTemplate Empty { get; } = new(System.Array.Empty<DynamicSqlBlock>(), false, null);
}

internal static class DynamicSqlParser
{
    /// <summary>C# の式で書かれた条件を、 この文字と名前に置き換えて渡す (<see cref="SqlExpressionBinder"/>)。</summary>
    internal const char NamedConditionMarker = '\uE010';

    /// <summary>引数と定数の比較だけの条件か。 それ以外の条件は C# の式として扱う。</summary>
    public static bool IsSimpleCondition(string text) => TryParseBoolExpression(text) is not null;

    /// <summary>
    /// SQL 内に <c>{{</c> が出現するかで動的構文の有無を判定する (高速判定)。
    /// </summary>
    public static bool ContainsDynamicSyntax(string? sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return false;
        }
        return FindTag(sql!, 0) >= 0;
    }

    /// <summary><c>{{</c> の位置。 文字列と comment の中は、 PostgreSQL の配列 (<c>'{{1,2}}'</c>) などなので対象外。</summary>
    private static int FindTag(string sql, int from)
    {
        if (sql.IndexOf("{{", from, StringComparison.Ordinal) < 0)
        {
            return -1;
        }
        for (var i = from; i + 1 < sql.Length;)
        {
            if (sql[i] == '{' && sql[i + 1] == '{')
            {
                return i;
            }
            i = Math.Max(i + 1, SqlTokenizer.SkipQuoted(sql, i, out _));
        }
        return -1;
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
                new[] { new DynamicSqlBlock(DynamicBlockKind.Static, sql!, null, null) },
                hasDynamicBlocks: false,
                parseErrorMessage: null);
        }

        var blocks = new List<DynamicSqlBlock>();
        var cursor = 0;
        var s = sql!;

        while (cursor < s.Length)
        {
            var openIdx = FindTag(s, cursor);
            if (openIdx < 0)
            {
                // 残りすべて static
                blocks.Add(new DynamicSqlBlock(DynamicBlockKind.Static, s.Substring(cursor), null, null));
                break;
            }

            // {{ の直前までを static として確定
            if (openIdx > cursor)
            {
                blocks.Add(new DynamicSqlBlock(DynamicBlockKind.Static, s.Substring(cursor, openIdx - cursor), null, null));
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

            if (tagContent == "else")
            {
                // {{else}} だが対応する {{if}} 外で出現 → エラー
                return Error("unexpected '{{else}}' at position " + openIdx + " (no enclosing '{{if}}')");
            }

            if (!IsIfTag(tagContent, out var conditionText))
            {
                return Error("unrecognized tag '{{" + tagContent + "}}' at position " + openIdx);
            }

            var conditionParsed = TryParseBoolExpression(conditionText);
            if (conditionParsed is null)
            {
                return Error("invalid condition '" + conditionText + "' at position " + openIdx);
            }

            // 本体: {{/if}} まで。 ネスト禁止、 {{else}} は最大 1 個まで。
            var bodyStart = closeIdx + 2;
            var scanFrom = bodyStart;
            string? elseText = null;
            var thenEnd = -1;
            var elseStart = -1;
            var closingTagBegin = -1;
            var closingTagEnd = -1;

            while (true)
            {
                var nextTag = FindTag(s, scanFrom);
                if (nextTag < 0)
                {
                    return Error("'{{if}}' block opened at position " + openIdx + " is not closed");
                }
                var nextTagAfter = nextTag + 2;
                var nextTagEnd = s.IndexOf("}}", nextTagAfter, StringComparison.Ordinal);
                if (nextTagEnd < 0)
                {
                    return Error("unterminated closing '{{' tag at position " + nextTag);
                }
                var nextTagContent = s.Substring(nextTagAfter, nextTagEnd - nextTagAfter).Trim();

                if (nextTagContent == "/if")
                {
                    closingTagBegin = nextTag;
                    closingTagEnd = nextTagEnd;
                    if (thenEnd < 0) thenEnd = nextTag;
                    break;
                }

                if (nextTagContent == "else")
                {
                    if (elseStart >= 0)
                    {
                        return Error("duplicate '{{else}}' for '{{if}}' at position " + openIdx);
                    }
                    thenEnd = nextTag;
                    elseStart = nextTagEnd + 2;
                    scanFrom = elseStart;
                    continue;
                }

                // それ以外 (ネストの {{if}} や unknown tag)
                if (IsIfTag(nextTagContent, out _))
                {
                    return Error("nested '{{if}}' at position " + nextTag + " is not supported in v3.4 (use a flat structure)");
                }
                return Error("expected '{{/if}}' or '{{else}}' but found '{{" + nextTagContent + "}}' at position " + nextTag);
            }

            string thenText;
            if (elseStart >= 0)
            {
                thenText = s.Substring(bodyStart, thenEnd - bodyStart);
                elseText = s.Substring(elseStart, closingTagBegin - elseStart);
            }
            else
            {
                thenText = s.Substring(bodyStart, thenEnd - bodyStart);
            }

            blocks.Add(new DynamicSqlBlock(DynamicBlockKind.If, thenText, conditionParsed, elseText));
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
        // "if" の直後に空白なしで識別子文字なら別 tag ('ifname' 等)
        if (c == '_' || char.IsLetterOrDigit(c))
        {
            conditionText = string.Empty;
            return false;
        }
        // "if" の直後が '(' / '!' / 比較演算子の先頭文字なら式と見做す
        conditionText = content.Substring(2).Trim();
        return true;
    }

    // ===== v3.4 PR#26: boolean expression parser (recursive descent) =====
    // Grammar:
    //   Or  := And ('||' And)*
    //   And := Unary ('&&' Unary)*
    //   Unary := '!' Unary | Primary
    //   Primary := '(' Or ')' | Comparison
    //   Comparison := ident op literal

    private static BoolExpr? TryParseBoolExpression(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var p = new BoolExprParser(text);
        var expr = p.ParseOr();
        if (expr is null) return null;
        p.SkipWhitespace();
        if (!p.AtEnd) return null;
        return expr;
    }

    private sealed class BoolExprParser
    {
        private readonly string _text;
        private int _pos;

        public BoolExprParser(string text) { _text = text; _pos = 0; }

        public bool AtEnd => _pos >= _text.Length;

        public void SkipWhitespace()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
        }

        public BoolExpr? ParseOr()
        {
            var left = ParseAnd();
            if (left is null) return null;
            while (true)
            {
                SkipWhitespace();
                if (!Match("||")) return left;
                var right = ParseAnd();
                if (right is null) return null;
                left = new BoolExprOr(left, right);
            }
        }

        private BoolExpr? ParseAnd()
        {
            var left = ParseUnary();
            if (left is null) return null;
            while (true)
            {
                SkipWhitespace();
                if (!Match("&&")) return left;
                var right = ParseUnary();
                if (right is null) return null;
                left = new BoolExprAnd(left, right);
            }
        }

        private BoolExpr? ParseUnary()
        {
            SkipWhitespace();
            if (_pos < _text.Length && _text[_pos] == '!' && !(_pos + 1 < _text.Length && _text[_pos + 1] == '='))
            {
                _pos++; // consume '!'
                var inner = ParseUnary();
                if (inner is null) return null;
                return new BoolExprNot(inner);
            }
            return ParsePrimary();
        }

        private BoolExpr? ParsePrimary()
        {
            SkipWhitespace();
            if (_pos >= _text.Length) return null;
            if (_text[_pos] == '(')
            {
                _pos++; // consume '('
                var inner = ParseOr();
                if (inner is null) return null;
                SkipWhitespace();
                if (_pos >= _text.Length || _text[_pos] != ')') return null;
                _pos++; // consume ')'
                return new BoolExprGroup(inner);
            }
            if (_text[_pos] == NamedConditionMarker)
            {
                var start = ++_pos;
                while (_pos < _text.Length && IsIdentChar(_text[_pos], firstChar: false)) _pos++;
                return new BoolExprNamed(_text.Substring(start, _pos - start));
            }
            // 比較 atom: ident op literal
            var cmp = TryParseComparisonAtCursor();
            if (cmp is null) return null;
            return new BoolExprComparison(cmp.Value);
        }

        private DynamicCondition? TryParseComparisonAtCursor()
        {
            SkipWhitespace();
            var start = _pos;
            if (_pos >= _text.Length) return null;
            if (!IsIdentChar(_text[_pos], firstChar: true)) return null;
            while (_pos < _text.Length && IsIdentChar(_text[_pos], firstChar: false)) _pos++;
            var paramName = _text.Substring(start, _pos - start);
            SkipWhitespace();

            DynamicComparisonOperator op;
            if (StartsWithAt(_text, _pos, "==")) { op = DynamicComparisonOperator.Equal; _pos += 2; }
            else if (StartsWithAt(_text, _pos, "!=")) { op = DynamicComparisonOperator.NotEqual; _pos += 2; }
            else if (StartsWithAt(_text, _pos, ">=")) { op = DynamicComparisonOperator.GreaterOrEqual; _pos += 2; }
            else if (StartsWithAt(_text, _pos, "<=")) { op = DynamicComparisonOperator.LessOrEqual; _pos += 2; }
            else if (StartsWithAt(_text, _pos, ">")) { op = DynamicComparisonOperator.GreaterThan; _pos += 1; }
            else if (StartsWithAt(_text, _pos, "<")) { op = DynamicComparisonOperator.LessThan; _pos += 1; }
            else return null;

            SkipWhitespace();
            if (_pos >= _text.Length) return null;

            if (TryParseLiteral(_text, ref _pos, out var kind, out var value))
            {
                return new DynamicCondition(paramName, op, kind, value);
            }
            return null;
        }

        private bool Match(string token)
        {
            if (_pos + token.Length > _text.Length) return false;
            for (var k = 0; k < token.Length; k++)
            {
                if (_text[_pos + k] != token[k]) return false;
            }
            _pos += token.Length;
            return true;
        }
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
