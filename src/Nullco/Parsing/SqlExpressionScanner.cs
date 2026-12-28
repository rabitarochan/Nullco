using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis.CSharp;

namespace Nullco.Parsing;

/// <summary>SQL の中の C# の式。</summary>
/// <param name="Start"><c>@(</c> か、 <c>{{if</c> の条件の先頭の位置。</param>
/// <param name="End">式の直後の位置。 値の式では <c>)</c> の直後。</param>
/// <param name="Text">式の文字列。</param>
/// <param name="TextStart"><paramref name="Text"/> の先頭の位置。</param>
/// <param name="IsClosed">閉じ括弧があるか。</param>
internal readonly record struct SqlExpressionSpan(int Start, int End, string Text, int TextStart, bool IsCondition, bool IsClosed = true);

/// <summary>SQL から <c>@(…)</c> と <c>{{if …}}</c> の条件を探す。 終わりの位置は C# の字句解析で決めるため、 文字列の中の括弧に影響されない。</summary>
internal static class SqlExpressionScanner
{
    private const string ValueOpen = "@(";
    private const string TagOpen = "{{";
    private const string TagClose = "}}";

    public static bool MayContainExpression(string? sql)
        => sql is not null && (sql.Contains(ValueOpen) || sql.Contains(TagOpen));

    public static List<SqlExpressionSpan> Scan(string sql, CSharpParseOptions? options)
    {
        var spans = new List<SqlExpressionSpan>();
        var i = 0;
        while (i < sql.Length)
        {
            if (sql[i] == '\'')
            {
                i = SkipPast(sql, "'", i + 1);
            }
            else if (StartsWith(sql, i, "--"))
            {
                i = SkipPast(sql, "\n", i + 2);
            }
            else if (StartsWith(sql, i, "/*"))
            {
                i = SkipPast(sql, "*/", i + 2);
            }
            else if (StartsWith(sql, i, ValueOpen))
            {
                var close = FindClose(sql, i + ValueOpen.Length, isTag: false, options);
                if (close < 0)
                {
                    spans.Add(new SqlExpressionSpan(i, sql.Length, sql.Substring(i + ValueOpen.Length), i + ValueOpen.Length, IsCondition: false, IsClosed: false));
                    break;
                }
                spans.Add(new SqlExpressionSpan(i, close + 1, sql.Substring(i + ValueOpen.Length, close - i - ValueOpen.Length), i + ValueOpen.Length, IsCondition: false));
                i = close + 1;
            }
            else if (StartsWith(sql, i, TagOpen))
            {
                i = ScanTag(sql, i, options, spans);
            }
            else
            {
                i++;
            }
        }
        return spans;
    }

    private static int ScanTag(string sql, int open, CSharpParseOptions? options, List<SqlExpressionSpan> spans)
    {
        var start = open + TagOpen.Length;
        while (start < sql.Length && char.IsWhiteSpace(sql[start])) start++;
        var isIf = StartsWith(sql, start, "if") && start + 2 < sql.Length && !char.IsLetterOrDigit(sql[start + 2]) && sql[start + 2] != '_';
        if (!isIf)
        {
            return SkipPast(sql, TagClose, open + TagOpen.Length);
        }
        start += 2;
        var close = FindClose(sql, start, isTag: true, options);
        if (close < 0)
        {
            // 閉じていない {{if}} は DynamicSqlParser が報告する
            return SkipPast(sql, TagClose, start);
        }
        while (start < close && char.IsWhiteSpace(sql[start])) start++;
        var end = close;
        while (end > start && char.IsWhiteSpace(sql[end - 1])) end--;
        spans.Add(new SqlExpressionSpan(start, end, sql.Substring(start, end - start), start, IsCondition: true));
        return close + TagClose.Length;
    }

    /// <summary>対応する <c>)</c> か <c>}}</c> の位置。 無ければ -1。</summary>
    private static int FindClose(string sql, int from, bool isTag, CSharpParseOptions? options)
    {
        var parentheses = 0;
        var braces = 0;
        var position = from;
        foreach (var token in SyntaxFactory.ParseTokens(sql, offset: from, options: options))
        {
            var start = position + token.LeadingTrivia.FullSpan.Length;
            switch (token.Kind())
            {
                case SyntaxKind.EndOfFileToken:
                    return -1;
                case SyntaxKind.OpenParenToken:
                    parentheses++;
                    break;
                case SyntaxKind.CloseParenToken:
                    if (!isTag && parentheses == 0) return start;
                    parentheses--;
                    break;
                case SyntaxKind.OpenBraceToken:
                    braces++;
                    break;
                case SyntaxKind.CloseBraceToken:
                    if (isTag && braces == 0 && StartsWith(sql, start, TagClose)) return start;
                    braces--;
                    break;
            }
            position += token.FullSpan.Length;
        }
        return -1;
    }

    private static int SkipPast(string sql, string terminator, int from)
    {
        var index = from <= sql.Length ? sql.IndexOf(terminator, from, StringComparison.Ordinal) : -1;
        return index < 0 ? sql.Length : index + terminator.Length;
    }

    private static bool StartsWith(string text, int index, string value)
        => string.CompareOrdinal(text, index, value, 0, value.Length) == 0;
}
