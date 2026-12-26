using System;
using System.Text;

namespace Nullco.Emit;

/// <summary>
/// Nullco が組み立てた SQL を句ごとに改行する。 空白を改行に置き換えるだけで、 語や記号は変えない。
/// 手書きの SQL には使わない。
/// </summary>
internal static class SqlClauseFormatter
{
    private static readonly string[] Clauses = ["FROM", "SET", "WHERE", "GROUP BY", "HAVING", "ORDER BY", "LIMIT", "OFFSET", "FETCH FIRST", "FOR UPDATE", "FOR SHARE"];

    public static string BreakClauses(string sql)
    {
        var text = new StringBuilder(sql.Length + 32);
        var depth = 0;
        var isBetween = false;
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c is '\'' or '"' or '`' or '[')
            {
                var end = sql.IndexOf(c == '[' ? ']' : c, i + 1);
                if (end < 0) end = sql.Length - 1;
                text.Append(sql, i, end - i + 1);
                i = end;
                continue;
            }
            if (c == '(') depth++;
            if (c == ')') depth--;
            if (c != ' ' || depth > 0)
            {
                text.Append(c);
                continue;
            }
            var rest = i + 1;
            if (StartsWithWord(sql, rest, "BETWEEN"))
            {
                isBetween = true;
            }
            else if (isBetween && StartsWithWord(sql, rest, "AND"))
            {
                isBetween = false;
            }
            else if (StartsWithWord(sql, rest, "AND") || StartsWithWord(sql, rest, "OR"))
            {
                text.Append("\n  ");
                continue;
            }
            else if (StartsClause(sql, rest) && !IsPartOfPreviousClause(text, sql, rest))
            {
                text.Append('\n');
                continue;
            }
            text.Append(c);
        }
        return text.ToString();
    }

    private static bool StartsClause(string sql, int index)
    {
        foreach (var clause in Clauses)
        {
            if (StartsWithWord(sql, index, clause)) return true;
        }
        return false;
    }

    /// <summary><c>DELETE FROM</c> と <c>LIMIT n OFFSET m</c> は 1 行に収める。</summary>
    private static bool IsPartOfPreviousClause(StringBuilder text, string sql, int index)
    {
        var written = text.ToString();
        var line = written.Substring(written.LastIndexOf('\n') + 1);
        return (line == "DELETE" && StartsWithWord(sql, index, "FROM"))
            || (line.StartsWith("LIMIT ", StringComparison.Ordinal) && StartsWithWord(sql, index, "OFFSET"));
    }

    private static bool StartsWithWord(string sql, int index, string word)
        => string.CompareOrdinal(sql, index, word, 0, word.Length) == 0
            && (index + word.Length == sql.Length || sql[index + word.Length] is ' ' or '(' or ';');
}
