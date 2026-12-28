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
    // N-4: test hook for verifying that the pipeline tokenizes a given SQL string at most once
    // across a full generator run. Counts are keyed by the exact SQL text so that parallel xUnit
    // tests do not interfere with each other (tests use a unique SQL string).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> s_tokenizeCounts
        = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(System.StringComparer.Ordinal);
    internal static int TestHook_GetTokenizeCount(string sql) => s_tokenizeCounts.TryGetValue(sql, out var c) ? c : 0;
    internal static void TestHook_ResetTokenizeCounts() => s_tokenizeCounts.Clear();

    public static IReadOnlyList<SqlToken> Tokenize(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return System.Array.Empty<SqlToken>();
        }
        s_tokenizeCounts.AddOrUpdate(sql, 1, static (_, v) => v + 1);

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

            // v3.4 PR#23 Bug 2: placeholder 接頭辞を @ / : / $ の 3 種に拡張。
            // - @name  : SqlServer / 既存
            // - :name  : PostgreSql (Npgsql) / Oracle named placeholder
            // - $name  : PostgreSql 系 driver 一部互換 (named)
            // - $1     : PostgreSql 標準 positional (numbered)。 name は "1" として返す
            // PostgreSql の cast operator "::type" は placeholder ではないので skip する
            // (`::` punctuation token として 2 文字分進める)。
            if (c == ':' && i + 1 < sql.Length && sql[i + 1] == ':')
            {
                tokens.Add(new SqlToken(SqlTokenKind.Punctuation, i, 2, "::"));
                i += 2;
                continue;
            }
            if ((c == '@' || c == ':' || c == '$')
                && i + 1 < sql.Length
                && (IsIdentStart(sql[i + 1]) || (c == '$' && char.IsDigit(sql[i + 1]))))
            {
                var start = i;
                i++;
                if (c == '$' && char.IsDigit(sql[i]))
                {
                    // numbered placeholder ($1, $2, $123 ...) — digits only follow
                    while (i < sql.Length && char.IsDigit(sql[i])) i++;
                }
                else
                {
                    while (i < sql.Length && IsIdentPart(sql[i])) i++;
                }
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
        return StartsWithSelect(Tokenize(sql));
    }

    public static bool StartsWithSelect(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return false;
        }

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

    /// <summary>
    /// v3.4 PR#24: PostgreSql の <c>INSERT/UPDATE/DELETE ... RETURNING ...</c> を検出する。
    /// 文字列リテラル / コメント内の "RETURNING" は無視し、 識別子 / キーワードとして
    /// 単独 token になっている "RETURNING" を case-insensitive で検出する。
    /// </summary>
    public static bool ContainsReturning(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return false;
        }
        return ContainsReturning(Tokenize(sql));
    }

    /// <summary>
    /// v3.4 PR#24: <see cref="ContainsReturning(string)"/> の tokens 受けオーバーロード。
    /// N-4 cache 健全性のため、 既に <see cref="Tokenize"/> 済の token 列を再走査せずに済む。
    /// </summary>
    public static bool ContainsReturning(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return false;
        }
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            // Identifier / Keyword のみ検査。 文字列リテラル / コメント / placeholder 等は対象外。
            if (t.Kind != SqlTokenKind.Identifier && t.Kind != SqlTokenKind.Keyword)
            {
                continue;
            }
            if (Eq(t.Text, "RETURNING"))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// SQL のどれかの文が行を返すか。 返さなければ、 整数の戻り値は変更した行数になる。
    /// <c>INSERT …; SELECT last_insert_rowid()</c> のように、 変更の後で値を読む SQL も行を返す。
    /// </summary>
    public static bool ReturnsRows(IReadOnlyList<SqlToken> tokens)
    {
        string? verb = null;
        var isFirst = true;
        var hasValues = false;
        var hasPendingOutput = false;
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == SqlTokenKind.Punctuation)
            {
                if (t.Text == "(") depth++;
                else if (t.Text == ")") depth--;
                else if (t.Text == ";" && depth == 0)
                {
                    if (hasPendingOutput) return true;
                    verb = null;
                    isFirst = true;
                    hasValues = false;
                }
                continue;
            }
            // CTE の定義や副問い合わせの中は、 結果に関係しない
            if (depth != 0 || t.Kind is not (SqlTokenKind.Identifier or SqlTokenKind.Keyword))
            {
                continue;
            }
            if (Eq(t.Text, "SELECT") || (isFirst && Eq(t.Text, "VALUES")))
            {
                // INSERT INTO … SELECT は行の元で、 VALUES (…) の後の SELECT は次の文
                if (verb != "INSERT" || hasValues) return true;
            }
            else if (Eq(t.Text, "VALUES"))
            {
                hasValues = true;
            }
            else if (Eq(t.Text, "RETURNING") || (Eq(t.Text, "OUTPUT") && verb is not null))
            {
                hasPendingOutput = true;
            }
            else if (Eq(t.Text, "INTO") && hasPendingOutput)
            {
                // 変数や表に書き出すなら、 行は返らない
                hasPendingOutput = false;
            }
            else if (verb is null && (Eq(t.Text, "INSERT") || Eq(t.Text, "UPDATE") || Eq(t.Text, "DELETE") || Eq(t.Text, "MERGE") || Eq(t.Text, "EXEC") || Eq(t.Text, "EXECUTE")))
            {
                verb = t.Text.ToUpperInvariant();
            }
            isFirst = false;
        }
        return hasPendingOutput;
    }

    public static IReadOnlyList<string> ExtractPlaceholderNames(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return System.Array.Empty<string>();
        }
        return ExtractPlaceholderNames(Tokenize(sql));
    }

    public static IReadOnlyList<string> ExtractPlaceholderNames(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return System.Array.Empty<string>();
        }
        var result = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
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
        return FindInClauseExpansions(Tokenize(sql));
    }

    public static IReadOnlyList<InClauseMatch> FindInClauseExpansions(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return System.Array.Empty<InClauseMatch>();
        }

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

    /// <summary>
    /// 最外 (= 括弧深度 0) で最後の文 (`;` で区切られた最後の文) の末尾近傍に出現する
    /// `ORDER BY ...` 句を除去した SQL を返す。 該当箇所が無ければ入力をそのまま返す。
    /// 末尾の `;` および trailing whitespace/comment は保持しない。 サブクエリ内 / CTE 定義内の
    /// `ORDER BY` は対象外。 主に `Page&lt;T&gt;` の COUNT wrap 用 (subquery 内の ORDER BY が
    /// 意味を持たない dialect 向け) 派生クエリ生成で使用する。
    /// </summary>
    public static string StripTrailingOrderBy(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return sql;
        }
        return StripTrailingOrderBy(sql, Tokenize(sql));
    }

    public static string StripTrailingOrderBy(string sql, IReadOnlyList<SqlToken> tokens)
    {
        if (string.IsNullOrEmpty(sql) || tokens.Count == 0)
        {
            return sql;
        }

        // 最後の文の開始 (depth 0 の最後の `;` の直後 — ただし `;` 以降が trivia のみなら
        // その `;` は文末扱いとし、 statementStart は更新しない) を求める
        var statementStart = 0;
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == SqlTokenKind.Punctuation)
            {
                if (t.Text == "(") depth++;
                else if (t.Text == ")") depth--;
                else if (depth == 0 && t.Text == ";")
                {
                    var afterSemi = SkipTrivia(tokens, i + 1);
                    if (afterSemi < tokens.Count)
                    {
                        statementStart = i + 1;
                    }
                }
            }
        }

        // 最後の文の中で depth 0 の `ORDER BY` を末尾近傍から逆走で探す
        depth = 0;
        // 末尾までスキャンしながら depth を立て直す必要があるため、 順方向で depth を追従しつつ
        // 最後の depth 0 の ORDER BY のインデックスを記録する。
        var orderIdx = -1;
        for (var i = statementStart; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == SqlTokenKind.Punctuation)
            {
                if (t.Text == "(") depth++;
                else if (t.Text == ")") depth--;
                continue;
            }
            if (depth != 0)
            {
                continue;
            }
            if (t.Kind == SqlTokenKind.Keyword && Eq(t.Text, "ORDER"))
            {
                var byIdx = SkipTrivia(tokens, i + 1);
                if (byIdx < tokens.Count
                    && tokens[byIdx].Kind == SqlTokenKind.Keyword
                    && Eq(tokens[byIdx].Text, "BY"))
                {
                    orderIdx = i;
                }
            }
        }

        if (orderIdx < 0)
        {
            return sql;
        }

        // ORDER BY 句の終端は: 次の depth 0 の `;` まで、 もしくは末尾。
        // (本実装は v3.0 時点では LIMIT/OFFSET 等の後置句は想定外。 Page<T> COUNT wrap 用
        // 派生クエリは元 SQL の末尾 ORDER BY が単独で残っているケースを対象とする。)
        // ORDER BY 句の直前の trailing whitespace も削る。
        var cutFrom = orderIdx;
        // 先行 trivia (whitespace / comment) を含めて削るため、 cutFrom の手前の trivia を巻き戻す
        while (cutFrom > 0)
        {
            var prevKind = tokens[cutFrom - 1].Kind;
            if (prevKind == SqlTokenKind.Whitespace
                || prevKind == SqlTokenKind.LineComment
                || prevKind == SqlTokenKind.BlockComment)
            {
                cutFrom--;
            }
            else
            {
                break;
            }
        }

        var startPos = tokens[cutFrom].Position;
        return sql.Substring(0, startPos);
    }

    /// <summary>SQL の末尾の <c>;</c> と、 その後ろを除く。</summary>
    public static string TrimStatementEnd(string sql, IReadOnlyList<SqlToken> tokens)
    {
        for (var i = tokens.Count - 1; i >= 0; i--)
        {
            if (tokens[i].Kind is SqlTokenKind.Whitespace or SqlTokenKind.LineComment or SqlTokenKind.BlockComment) continue;
            if (tokens[i].Text != ";") break;
            sql = sql.Substring(0, tokens[i].Position);
        }
        return sql;
    }

    public static IReadOnlyList<StructuralPlaceholderMatch> FindStructuralPlaceholders(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return System.Array.Empty<StructuralPlaceholderMatch>();
        }
        return FindStructuralPlaceholders(Tokenize(sql));
    }

    public static IReadOnlyList<StructuralPlaceholderMatch> FindStructuralPlaceholders(IReadOnlyList<SqlToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return System.Array.Empty<StructuralPlaceholderMatch>();
        }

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
