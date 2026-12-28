using System.Collections.Generic;
using Nullco.Models;

namespace Nullco.Parsing;

internal readonly record struct SelectProjectionResult(bool IsSelectStar, IReadOnlyList<string> ColumnNames);

internal static class SelectProjectionAnalyzer
{
    public static SelectProjectionResult Analyze(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return new SelectProjectionResult(IsSelectStar: false, ColumnNames: System.Array.Empty<string>());
        }
        return Analyze(SqlTokenizer.Tokenize(sql));
    }

    public static SelectProjectionResult Analyze(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return new SelectProjectionResult(IsSelectStar: false, ColumnNames: System.Array.Empty<string>());
        }

        var i = FindSelectIndex(tokens);
        if (i < 0)
        {
            return new SelectProjectionResult(IsSelectStar: false, ColumnNames: System.Array.Empty<string>());
        }

        // SELECT の直後を見て、 SELECT * かどうかを判定
        var first = SkipTrivia(tokens, i + 1);
        if (first < tokens.Count
            && tokens[first].Kind == SqlTokenKind.Other
            && tokens[first].Text == "*")
        {
            return new SelectProjectionResult(IsSelectStar: true, ColumnNames: System.Array.Empty<string>());
        }

        // SELECT 句末 (FROM 等) までを , で区切って各 item の Identifier を抽出
        var columns = new List<string>();
        var itemStart = first;
        var pos = first;
        while (pos < tokens.Count)
        {
            var t = tokens[pos];
            if (IsSelectListTerminator(t))
            {
                AppendColumnFromItem(tokens, itemStart, pos, columns);
                break;
            }
            if (t.Kind == SqlTokenKind.Punctuation && t.Text == ",")
            {
                AppendColumnFromItem(tokens, itemStart, pos, columns);
                itemStart = pos + 1;
            }
            pos++;
        }
        if (pos >= tokens.Count)
        {
            AppendColumnFromItem(tokens, itemStart, pos, columns);
        }

        return new SelectProjectionResult(IsSelectStar: false, ColumnNames: columns);
    }

    private static void AppendColumnFromItem(IReadOnlyList<SqlToken> tokens, int start, int endExclusive, List<string> columns)
    {
        // item 末尾から逆走して最後の Identifier を採用 (= alias を優先、無ければ列名)
        for (var i = endExclusive - 1; i >= start; i--)
        {
            var t = tokens[i];
            if (t.Kind == SqlTokenKind.Whitespace || t.Kind == SqlTokenKind.LineComment || t.Kind == SqlTokenKind.BlockComment) continue;
            if (t.Kind == SqlTokenKind.Identifier)
            {
                columns.Add(t.Text);
                return;
            }
            // 末尾が Identifier 以外 (式や関数呼び出し等) はスキップ
            return;
        }
    }

    private static bool IsSelectListTerminator(SqlToken t)
    {
        // FROM is registered in SqlTokenizer's keyword set, so a Kind == Keyword + text match suffices.
        return t.Kind == SqlTokenKind.Keyword
            && string.Equals(t.Text, "FROM", System.StringComparison.OrdinalIgnoreCase);
    }

    public static string ExpandSelectStar(string sql, EntityShapeModel entity)
    {
        if (entity.Columns.Length == 0 || entity.ConstructionMode == EntityConstructionMode.SingleValue)
        {
            return sql;
        }
        var names = new string[entity.Columns.Length];
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            names[i] = entity.Columns[i].ColumnName;
        }
        return ExpandSelectStar(sql, names);
    }

    public static string ExpandSelectStar(string sql, IReadOnlyList<SqlToken> tokens, EntityShapeModel entity)
    {
        if (entity.Columns.Length == 0 || entity.ConstructionMode == EntityConstructionMode.SingleValue)
        {
            return sql;
        }
        var names = new string[entity.Columns.Length];
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            names[i] = entity.Columns[i].ColumnName;
        }
        return ExpandSelectStar(sql, tokens, names);
    }

    public static string ExpandSelectStar(string sql, IReadOnlyList<string> entityColumnNames)
    {
        if (string.IsNullOrWhiteSpace(sql) || entityColumnNames is null || entityColumnNames.Count == 0)
        {
            return sql;
        }
        return ExpandSelectStar(sql, SqlTokenizer.Tokenize(sql), entityColumnNames);
    }

    public static string ExpandSelectStar(string sql, IReadOnlyList<SqlToken> tokens, IReadOnlyList<string> entityColumnNames)
    {
        if (string.IsNullOrWhiteSpace(sql) || entityColumnNames is null || entityColumnNames.Count == 0 || tokens.Count == 0)
        {
            return sql;
        }

        // UNION などでつないだ SELECT は、 列の並びを揃える必要がある。 どれか 1 つでも * だけでなければ、 書かれたとおりに実行する
        var stars = new List<SqlToken>();
        foreach (var select in FindStatementSelects(tokens))
        {
            var first = SkipTrivia(tokens, select + 1);
            var next = SkipTrivia(tokens, first + 1);
            if (first >= tokens.Count
                || tokens[first].Kind != SqlTokenKind.Other
                || tokens[first].Text != "*"
                || (next < tokens.Count && !IsSelectListTerminator(tokens[next])))
            {
                return sql;
            }
            stars.Add(tokens[first]);
        }

        var columnList = string.Join(", ", entityColumnNames);
        for (var i = stars.Count - 1; i >= 0; i--)
        {
            sql = sql.Substring(0, stars[i].Position) + columnList + sql.Substring(stars[i].Position + stars[i].Length);
        }
        return sql;
    }

    /// <summary>
    /// 最後の文の、 括弧の外にある SELECT の位置。 UNION などでつないだものは全て返す。
    /// CTE の定義と副問い合わせの SELECT は含まない。
    /// </summary>
    private static List<int> FindStatementSelects(IReadOnlyList<SqlToken> tokens)
    {
        var found = new List<int>();
        var isNewStatement = false;
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == SqlTokenKind.Punctuation)
            {
                if (t.Text == "(") depth++;
                else if (t.Text == ")") depth--;
                else if (t.Text == ";" && depth == 0) isNewStatement = true;
            }
            else if (depth == 0
                && t.Kind == SqlTokenKind.Keyword
                && string.Equals(t.Text, "SELECT", System.StringComparison.OrdinalIgnoreCase))
            {
                if (isNewStatement) found.Clear();
                isNewStatement = false;
                found.Add(i);
            }
        }
        return found;
    }

    private static int FindSelectIndex(IReadOnlyList<SqlToken> tokens)
    {
        // 最終的な (最後に出現する) SELECT を採用 (CTE の WITH ... AS (...) SELECT も末尾の SELECT 句のみを対象に)
        var found = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == SqlTokenKind.Keyword
                && string.Equals(tokens[i].Text, "SELECT", System.StringComparison.OrdinalIgnoreCase))
            {
                found = i;
            }
        }
        return found;
    }

    private static int SkipTrivia(IReadOnlyList<SqlToken> tokens, int from)
    {
        var i = from;
        while (i < tokens.Count)
        {
            var k = tokens[i].Kind;
            if (k == SqlTokenKind.Whitespace || k == SqlTokenKind.LineComment || k == SqlTokenKind.BlockComment) i++;
            else break;
        }
        return i;
    }
}
