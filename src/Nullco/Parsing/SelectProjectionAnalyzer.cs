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

        // UNION などでつないだ結果の列名は、 最初の SELECT で決まる
        var selects = FindStatementSelects(tokens);
        if (selects.Count == 0)
        {
            return new SelectProjectionResult(IsSelectStar: false, ColumnNames: System.Array.Empty<string>());
        }
        var i = selects[0];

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
        var depth = 0;
        var pos = first;
        for (; pos < tokens.Count; pos++)
        {
            var t = tokens[pos];
            if (t.Text == "(") depth++;
            else if (t.Text == ")") depth--;
            else if (depth == 0 && EndsSelectList(t)) break;
            else if (depth == 0 && t.Text == ",")
            {
                AppendColumnFromItem(tokens, itemStart, pos, columns);
                itemStart = pos + 1;
            }
        }
        AppendColumnFromItem(tokens, itemStart, pos, columns);

        return new SelectProjectionResult(IsSelectStar: false, ColumnNames: columns);
    }

    private static void AppendColumnFromItem(IReadOnlyList<SqlToken> tokens, int start, int endExclusive, List<string> columns)
    {
        // 別名か列名だけで終わる項目の名前を採用する。 式の途中の識別子は、 列名ではない
        var words = new List<SqlToken>();
        for (var i = start; i < endExclusive; i++)
        {
            if (tokens[i].Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.LineComment or SqlTokenKind.BlockComment)) words.Add(tokens[i]);
        }
        if (words.Count == 0 || words[words.Count - 1] is not { Kind: SqlTokenKind.Identifier } last
            || last.Text[0] is '"' or '`' or '[' or '@' || Is(last, "END") || Is(last, "NULL"))
        {
            return;
        }
        var isName = words.Count == 1
            || words[words.Count - 2] is { Kind: SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.StringLiteral or SqlTokenKind.Placeholder } or { Text: "." or ")" or "]" }
            || char.IsDigit(words[words.Count - 2].Text[0]);
        if (isName)
        {
            columns.Add(last.Text);
        }
    }

    private static bool Is(SqlToken token, string word) => string.Equals(token.Text, word, System.StringComparison.OrdinalIgnoreCase);

    /// <summary>FROM の無い SELECT も、 次の句か次の SELECT の前で終わる。</summary>
    private static bool EndsSelectList(SqlToken token)
        => token.Text == ";" || IsSelectListTerminator(token)
            || (token.Kind is SqlTokenKind.Keyword or SqlTokenKind.Identifier
                && (Is(token, "UNION") || Is(token, "EXCEPT") || Is(token, "INTERSECT") || Is(token, "INTO") || Is(token, "WHERE") || Is(token, "ORDER") || Is(token, "LIMIT")));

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
