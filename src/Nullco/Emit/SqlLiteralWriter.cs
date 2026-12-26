using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Nullco.Emit;

/// <summary>
/// SQL を C# の文字列リテラルとして出力する。 引用符も改行も無い SQL は <c>"..."</c>、 それ以外は raw string literal にして、
/// 生成コードの SQL をそのまま読み、 DB のツールへ貼り付けられるようにする。
/// </summary>
internal static class SqlLiteralWriter
{
    public static void Write(IndentedWriter writer, string sql, bool useRawStrings)
        => Write(writer, new[] { SqlPart.Text(sql) }, useRawStrings);

    /// <summary>式を含まなければ定数、 含めば補間文字列になる。 行末の <c>;</c> は呼び出し側が書く。</summary>
    public static void Write(IndentedWriter writer, IReadOnlyList<SqlPart> parts, bool useRawStrings)
    {
        var texts = parts.Where(static p => !p.IsExpression).Select(static p => p.Value).ToList();
        var hasExpressions = parts.Any(static p => p.IsExpression);
        if (!texts.Any(static t => t.IndexOfAny(['"', '\\', '\n', '\r']) >= 0) || !texts.All(IsPrintable))
        {
            WriteEscaped(writer, parts, hasExpressions);
        }
        else if (useRawStrings)
        {
            WriteRaw(writer, parts, texts, hasExpressions);
        }
        else if (parts.Any(static p => p.IsExpression && p.Value.IndexOf('"') >= 0))
        {
            // C# 10 以前の verbatim 補間文字列では、 式の中に引用符を書けない
            WriteEscaped(writer, parts, hasExpressions);
        }
        else
        {
            WriteVerbatim(writer, parts, hasExpressions);
        }
    }

    /// <summary>条件式など、 SQL の短い断片を 1 行に書く。</summary>
    public static void WriteInline(IndentedWriter writer, IReadOnlyList<SqlPart> parts)
        => WriteEscaped(writer, parts, parts.Any(static p => p.IsExpression));

    /// <summary>通常の文字列リテラル。</summary>
    public static string Escape(string value) => "\"" + EscapeBody(value) + "\"";

    private static void WriteEscaped(IndentedWriter writer, IReadOnlyList<SqlPart> parts, bool hasExpressions)
    {
        writer.Write(hasExpressions ? "$\"" : "\"");
        foreach (var part in parts)
        {
            if (part.IsExpression) writer.Write("{" + part.Value + "}");
            else if (part.Value.Length > 0) writer.Write(hasExpressions ? DoubleBraces(EscapeBody(part.Value)) : EscapeBody(part.Value));
        }
        writer.Write("\"");
    }

    private static void WriteVerbatim(IndentedWriter writer, IReadOnlyList<SqlPart> parts, bool hasExpressions)
    {
        var text = new StringBuilder(hasExpressions ? "$@\"" : "@\"");
        foreach (var part in parts)
        {
            if (part.IsExpression)
            {
                text.Append('{').Append(part.Value).Append('}');
                continue;
            }
            var escaped = part.Value.Replace("\"", "\"\"");
            text.Append(hasExpressions ? DoubleBraces(escaped) : escaped);
        }
        writer.Write(text.Append('"').ToString());
    }

    private static void WriteRaw(IndentedWriter writer, IReadOnlyList<SqlPart> parts, List<string> texts, bool hasExpressions)
    {
        var quotes = new string('"', Math.Max(3, texts.Max(static t => LongestRun(t, '"')) + 1));
        var dollars = hasExpressions ? Math.Max(texts.Max(static t => LongestRun(t, '{')), texts.Max(static t => LongestRun(t, '}'))) + 1 : 0;
        var open = new string('{', dollars);
        var close = new string('}', dollars);
        var body = string.Concat(parts.Select(p => p.IsExpression ? open + p.Value + close : p.Value));

        writer.WriteLine(new string('$', dollars) + quotes);
        using (writer.BeginScope())
        {
            var start = 0;
            while (true)
            {
                var end = body.IndexOf('\n', start);
                if (end < 0)
                {
                    writer.WriteLine(body.Substring(start));
                    break;
                }
                // CRLF も値の一部なので残す
                writer.WriteLine(body.Substring(start, end - start));
                start = end + 1;
            }
            writer.Write(quotes);
        }
    }

    /// <summary>raw string や verbatim string に直接書ける文字だけか。 単独の CR や U+2028 は C# の改行として扱われる。</summary>
    private static bool IsPrintable(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 >= text.Length || text[i + 1] != '\n') return false;
            }
            else if (c is not ('\n' or '\t') && NeedsEscape(c))
            {
                return false;
            }
        }
        return true;
    }

    private static bool NeedsEscape(char c) => char.IsControl(c) || c is '\u2028' or '\u2029' || char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    private static string EscapeBody(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': text.Append("\\\\"); break;
                case '"': text.Append("\\\""); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default:
                    if (NeedsEscape(c)) text.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else text.Append(c);
                    break;
            }
        }
        return text.ToString();
    }

    private static string DoubleBraces(string text) => text.Replace("{", "{{").Replace("}", "}}");

    private static int LongestRun(string text, char c)
    {
        int longest = 0, run = 0;
        foreach (var x in text)
        {
            run = x == c ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        return longest;
    }
}
