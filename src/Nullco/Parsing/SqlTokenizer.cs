using System;
using System.Collections.Generic;

namespace Nullco.Parsing;

internal enum SqlTokenKind
{
    Whitespace,
    LineComment,
    BlockComment,
    StringLiteral,
    Placeholder,
    Keyword,
    Identifier,
    Punctuation,
    Other,
}

internal readonly record struct SqlToken(SqlTokenKind Kind, int Position, int Length, string Text);

internal readonly record struct InClauseMatch(string ParamName, int Position, int Length);

internal readonly record struct StructuralPlaceholderMatch(string Name, int Position, int Length);

internal static class SqlTokenizer
{
    public static IReadOnlyList<SqlToken> Tokenize(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return System.Array.Empty<SqlToken>();
        }

        var tokens = new List<SqlToken>();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];

            if (char.IsWhiteSpace(c))
            {
                var start = i;
                while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
                tokens.Add(new SqlToken(SqlTokenKind.Whitespace, start, i - start, sql.Substring(start, i - start)));
                continue;
            }

            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                var start = i;
                i += 2;
                while (i < sql.Length && sql[i] != '\n') i++;
                tokens.Add(new SqlToken(SqlTokenKind.LineComment, start, i - start, sql.Substring(start, i - start)));
                continue;
            }

            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var start = i;
                i += 2;
                // NOTE: v2.0 ではネストブロックコメントは非対応 (Postgres 等)。 最初の */ で閉じる。
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                if (i + 1 < sql.Length) i += 2;
                else i = sql.Length;
                tokens.Add(new SqlToken(SqlTokenKind.BlockComment, start, i - start, sql.Substring(start, i - start)));
                continue;
            }

            if (c == '\'')
            {
                var start = i;
                i++;
                while (i < sql.Length)
                {
                    if (sql[i] == '\'')
                    {
                        // '' は単一引用符のエスケープ
                        if (i + 1 < sql.Length && sql[i + 1] == '\'') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, start, i - start, sql.Substring(start, i - start)));
                continue;
            }

            if (c == '@' && i + 1 < sql.Length && IsIdentStart(sql[i + 1]))
            {
                var start = i;
                i++;
                while (i < sql.Length && IsIdentPart(sql[i])) i++;
                tokens.Add(new SqlToken(SqlTokenKind.Placeholder, start, i - start, sql.Substring(start, i - start)));
                continue;
            }

            if (IsIdentStart(c))
            {
                var start = i;
                while (i < sql.Length && IsIdentPart(sql[i])) i++;
                var text = sql.Substring(start, i - start);
                var kind = IsKeyword(text) ? SqlTokenKind.Keyword : SqlTokenKind.Identifier;
                tokens.Add(new SqlToken(kind, start, i - start, text));
                continue;
            }

            if (IsPunctuation(c))
            {
                tokens.Add(new SqlToken(SqlTokenKind.Punctuation, i, 1, c.ToString()));
                i++;
                continue;
            }

            tokens.Add(new SqlToken(SqlTokenKind.Other, i, 1, c.ToString()));
            i++;
        }
        return tokens;
    }

    public static bool StartsWithSelect(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return false;
        }

        var tokens = Tokenize(sql);
        var idx = SkipTrivia(tokens, 0);
        if (idx >= tokens.Count) return false;

        var first = tokens[idx];
        if (first.Kind == SqlTokenKind.Keyword && Eq(first.Text, "SELECT"))
        {
            return true;
        }
        if (first.Kind == SqlTokenKind.Keyword && Eq(first.Text, "WITH"))
        {
            // CTE: WITH name AS (...) [, ...] SELECT|INSERT|UPDATE|DELETE ...
            // 括弧のネストをスキップして、 最後の括弧閉じ後の最初のキーワードを判定する。
            idx++;
            var depth = 0;
            while (idx < tokens.Count)
            {
                var t = tokens[idx];
                if (t.Kind == SqlTokenKind.Punctuation)
                {
                    if (t.Text == "(") depth++;
                    else if (t.Text == ")") depth--;
                }
                else if (depth == 0 && t.Kind == SqlTokenKind.Keyword && Eq(t.Text, "SELECT"))
                {
                    return true;
                }
                else if (depth == 0 && t.Kind == SqlTokenKind.Keyword
                    && (Eq(t.Text, "INSERT") || Eq(t.Text, "UPDATE") || Eq(t.Text, "DELETE") || Eq(t.Text, "MERGE")))
                {
                    return false;
                }
                idx++;
            }
        }
        return false;
    }

    public static IReadOnlyList<string> ExtractPlaceholderNames(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return System.Array.Empty<string>();
        }
        var result = new List<string>();
        foreach (var t in Tokenize(sql))
        {
            if (t.Kind == SqlTokenKind.Placeholder)
            {
                // t.Text は "@name" 形式
                result.Add(t.Text.Substring(1));
            }
        }
        return result;
    }

    public static IReadOnlyList<InClauseMatch> FindInClauseExpansions(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return System.Array.Empty<InClauseMatch>();
        }

        var tokens = Tokenize(sql);
        var result = new List<InClauseMatch>();

        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind != SqlTokenKind.Keyword || !Eq(t.Text, "IN")) continue;

            var open = SkipTrivia(tokens, i + 1);
            if (open >= tokens.Count || tokens[open].Kind != SqlTokenKind.Punctuation || tokens[open].Text != "(") continue;

            var ph = SkipTrivia(tokens, open + 1);
            if (ph >= tokens.Count || tokens[ph].Kind != SqlTokenKind.Placeholder) continue;

            var close = SkipTrivia(tokens, ph + 1);
            if (close >= tokens.Count || tokens[close].Kind != SqlTokenKind.Punctuation || tokens[close].Text != ")") continue;

            var start = t.Position;
            var end = tokens[close].Position + tokens[close].Length;
            result.Add(new InClauseMatch(tokens[ph].Text.Substring(1), start, end - start));
            i = close;
        }
        return result;
    }

    public static IReadOnlyList<StructuralPlaceholderMatch> FindStructuralPlaceholders(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return System.Array.Empty<StructuralPlaceholderMatch>();
        }

        var tokens = Tokenize(sql);
        var result = new List<StructuralPlaceholderMatch>();
        for (var i = 0; i + 2 < tokens.Count; i++)
        {
            var open = tokens[i];
            if (open.Kind != SqlTokenKind.Other || open.Text != "{") continue;
            var ph = tokens[i + 1];
            if (ph.Kind != SqlTokenKind.Placeholder) continue;
            var close = tokens[i + 2];
            if (close.Kind != SqlTokenKind.Other || close.Text != "}") continue;

            var start = open.Position;
            var end = close.Position + close.Length;
            result.Add(new StructuralPlaceholderMatch(ph.Text.Substring(1), start, end - start));
            i += 2;
        }
        return result;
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

    private static bool IsIdentStart(char c) => c == '_' || char.IsLetter(c);
    private static bool IsIdentPart(char c) => c == '_' || char.IsLetterOrDigit(c);
    private static bool IsPunctuation(char c) => c == '(' || c == ')' || c == ',' || c == ';';

    private static bool Eq(string a, string b)
        => string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);

    private static bool IsKeyword(string text)
    {
        // Minimal set used by SELECT detection, IN-clause matching, CTE skip,
        // SELECT-list termination (FROM) and SQL clause delimiters (ORDER/BY/LIMIT/OFFSET).
        return Eq(text, "SELECT") || Eq(text, "WITH") || Eq(text, "INSERT") || Eq(text, "UPDATE")
            || Eq(text, "DELETE") || Eq(text, "MERGE") || Eq(text, "IN") || Eq(text, "AS")
            || Eq(text, "FROM") || Eq(text, "ORDER") || Eq(text, "BY")
            || Eq(text, "LIMIT") || Eq(text, "OFFSET");
    }
}
