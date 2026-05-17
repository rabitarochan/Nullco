using Nullco.Models;
using Nullco.Naming;
using System.Collections.Generic;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Parsing;

/// <summary>
/// QueryMethodParser は <see cref="NamingConventionKind.SnakeCase"/> を default として走るが、
/// MSBuild プロパティ NullcoNamingConvention で他の規約が指定されていた場合に、
/// 既に解析済みの <see cref="RawQueryMethod"/> を破棄せず column 名 / SQL 名を再生成する。
/// </summary>
internal static class NamingConventionRewriter
{
    public static RawQueryMethod Rewrite(RawQueryMethod raw, NamingConventionKind kind)
        => Rewrite(raw, kind, isCustomNaming: false);

    public static RawQueryMethod Rewrite(RawQueryMethod raw, NamingConventionKind kind, bool isCustomNaming)
    {
        // v3.2 PR#13: Custom NamingConvention は derived query にのみ適用 (inline [NullcoQuery] は
        // ユーザー責務で column 名を書いているため触らない)。 reader.GetOrdinal は emit 段で
        // options.IsCustomNamingConvention を見て常に runtime convert に切替えるので、 これで両立する。
        if (isCustomNaming && raw.Method.IsDerivedFromMethodName)
        {
            return RewriteForCustomNaming(raw);
        }

        if (kind == NamingConventionKind.SnakeCase)
        {
            return raw;
        }

        var method = raw.Method;

        // Entity columns: explicit があれば優先、 無ければ MemberName から再生成
        EntityShapeModel? newEntity = method.Entity;
        if (method.Entity is { } entity && entity.Columns.Length > 0)
        {
            var newColumns = new EntityColumnBinding[entity.Columns.Length];
            for (var i = 0; i < entity.Columns.Length; i++)
            {
                var col = entity.Columns[i];
                var newName = col.ExplicitColumnName ?? NamingConvention.Convert(kind, col.MemberName);
                newColumns[i] = new EntityColumnBinding(
                    ColumnName: newName,
                    MemberName: col.MemberName,
                    MemberTypeFullName: col.MemberTypeFullName,
                    IsNullable: col.IsNullable,
                    ExplicitColumnName: col.ExplicitColumnName,
                    IsEnum: col.IsEnum,
                    EnumUnderlyingTypeFullName: col.EnumUnderlyingTypeFullName);
            }
            newEntity = entity with { Columns = new EquatableArray<EntityColumnBinding>(newColumns) };
        }

        // POCO expansion: SqlName を PropertyName から再生成
        var newParameters = new ParameterModel[method.Parameters.Length];
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var p = method.Parameters[i];
            if (p.Kind != ParameterKind.Poco || p.ExpandedProperties.Length == 0)
            {
                newParameters[i] = p;
                continue;
            }
            var newProps = new PocoPropertyBinding[p.ExpandedProperties.Length];
            for (var j = 0; j < p.ExpandedProperties.Length; j++)
            {
                var prop = p.ExpandedProperties[j];
                var newSqlName = string.IsNullOrEmpty(prop.PropertyName)
                    ? prop.SqlName
                    : NamingConvention.Convert(kind, prop.PropertyName);
                newProps[j] = new PocoPropertyBinding(newSqlName, prop.AccessExpression, prop.TypeFullName, prop.IsNullable, prop.PropertyName);
            }
            newParameters[i] = p with { ExpandedProperties = new EquatableArray<PocoPropertyBinding>(newProps) };
        }

        // Sql が SELECT * を含む場合は SnakeCase で展開済の列名を一旦戻して、
        // 新しい命名規約で再展開する。 元の SELECT * へ戻す手段は無いので
        // 「Entity 列を新規約で再展開した結果」で SQL 内の旧列リストを置き換える簡易戦略を取る。
        // 具体的には QueryMethodParser 時点で展開直後の SQL は
        // "SELECT <snake_list> FROM ..." 形を取るので、 該当部位を新規約の列リストに置換する。
        var newSql = method.Sql;
        if (method.Entity is { } prevEntity && newEntity is { } nextEntity && !string.IsNullOrWhiteSpace(method.Sql))
        {
            newSql = ReplaceExpandedColumnList(method.Sql, prevEntity, nextEntity);
        }

        // N-4: SQL が書き換わった場合は token cache を作り直す。 同じなら既存を流用。
        var newTokens = !string.Equals(newSql, method.Sql, System.StringComparison.Ordinal)
            ? (string.IsNullOrEmpty(newSql) ? EquatableArray<SqlToken>.Empty : new EquatableArray<SqlToken>(TokensArray(newSql)))
            : method.SqlTokens;

        var newMethod = method with
        {
            Sql = newSql,
            Entity = newEntity,
            Parameters = new EquatableArray<ParameterModel>(newParameters),
            SqlTokens = newTokens,
        };

        // 命名規約変更により NULL004/NULL005 のマッチング結果が変わるため再計算
        var newDiagnostics = RecomputePlaceholderDiagnostics(newMethod, raw.BindDiagnostics);

        return raw with { Method = newMethod, BindDiagnostics = newDiagnostics };
    }

    /// <summary>
    /// v3.2 PR#13: Custom NamingConvention 専用。 derived query SQL の column 名 / table 名を
    /// sentinel に置換する。 emit 段の <see cref="Nullco.Emit.MethodEmitter"/> が sentinel を
    /// runtime <c>__nullcoNaming.Convert(...)</c> + dialect quote に置き換える。
    /// EntityShape の columns ColumnName は維持 (Reader 側は別経路で sentinel-aware にする)。
    /// </summary>
    private static RawQueryMethod RewriteForCustomNaming(RawQueryMethod raw)
    {
        var method = raw.Method;
        if (method.Entity is not { } entity || entity.Columns.Length == 0)
        {
            return raw;
        }
        if (string.IsNullOrEmpty(method.Sql))
        {
            return raw;
        }

        // SQL 内に出てくる SnakeCase 列名を sentinel へ置換 (BuildSelectList シーケンス + 単独参照両方)。
        var newSql = method.Sql;
        var snakeList = JoinColumnNames(entity);
        var sentinelList = JoinSentinelColumnNames(entity);
        if (snakeList.Length > 0)
        {
            var idx = newSql.IndexOf(snakeList, System.StringComparison.Ordinal);
            if (idx >= 0)
            {
                newSql = newSql.Substring(0, idx) + sentinelList + newSql.Substring(idx + snakeList.Length);
            }
        }
        // 単独 column 参照 (WHERE 句 / UPDATE SET / ORDER BY) を 1 件ずつ置換。 longest-first で安全。
        var sorted = new List<EntityColumnBinding>(entity.Columns.Length);
        for (var i = 0; i < entity.Columns.Length; i++) sorted.Add(entity.Columns[i]);
        sorted.Sort(static (a, b) => b.ColumnName.Length.CompareTo(a.ColumnName.Length));
        foreach (var col in sorted)
        {
            var sentinel = MethodNameQueryParser.MakeColumnSentinel(col.MemberName);
            newSql = ReplaceQuotedAndPlain(newSql, col.ColumnName, sentinel);
        }
        // 同じく table 名 (= snake_case(ClassName)) を sentinel に置換。 ClassName を逆引きするには
        // Method.Entity.TypeFullName から末尾の class 名を取り、 snake_case 化したものを置換。
        var className = ExtractClassName(entity.TypeFullName);
        if (!string.IsNullOrEmpty(className))
        {
            var snakeTable = entity.TableName ?? NamingConvention.Convert(NamingConventionKind.SnakeCase, className);
            var tableSentinel = MethodNameQueryParser.MakeTableSentinel(className);
            newSql = ReplaceQuotedAndPlain(newSql, snakeTable, tableSentinel);
        }

        var newTokens = string.IsNullOrEmpty(newSql)
            ? EquatableArray<SqlToken>.Empty
            : new EquatableArray<SqlToken>(TokensArray(newSql));
        var newMethod = method with
        {
            Sql = newSql,
            SqlTokens = newTokens,
        };
        return raw with { Method = newMethod };
    }

    private static string ExtractClassName(string typeFullName)
    {
        if (string.IsNullOrEmpty(typeFullName)) return string.Empty;
        var idx = typeFullName.LastIndexOf('.');
        return idx < 0 ? typeFullName : typeFullName.Substring(idx + 1);
    }

    private static string JoinSentinelColumnNames(EntityShapeModel entity)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(MethodNameQueryParser.MakeColumnSentinel(entity.Columns[i].MemberName));
        }
        return sb.ToString();
    }

    /// <summary>
    /// SQL 中の <c>"name"</c> / <c>[name]</c> / <c>name</c> 形式の identifier 参照を sentinel に置換する。
    /// 単語境界を厳しめにチェック (前後が letter/digit/_ なら置換しない) して partial match を防ぐ。
    /// </summary>
    private static string ReplaceQuotedAndPlain(string sql, string identifier, string sentinel)
    {
        // quote 付きパターンを先に置換 (各 dialect の QuoteIdentifier 互換)
        sql = sql.Replace("\"" + identifier + "\"", sentinel);
        sql = sql.Replace("[" + identifier + "]", sentinel);
        // 素のパターン (DefaultDialect ベース) は単語境界を見て置換
        var sb = new System.Text.StringBuilder(sql.Length);
        var i = 0;
        while (i < sql.Length)
        {
            if (i + identifier.Length <= sql.Length
                && string.CompareOrdinal(sql, i, identifier, 0, identifier.Length) == 0
                && IsWordBoundary(sql, i - 1)
                && IsWordBoundary(sql, i + identifier.Length))
            {
                sb.Append(sentinel);
                i += identifier.Length;
            }
            else
            {
                sb.Append(sql[i]);
                i++;
            }
        }
        return sb.ToString();
    }

    private static bool IsWordBoundary(string s, int pos)
    {
        if (pos < 0 || pos >= s.Length) return true;
        var c = s[pos];
        // 通常の word boundary 判定に加えて、 SQL parameter prefix (@/:/?) が直前にあるものは
        // 「parameter placeholder の一部」とみなして boundary でないと扱う (column 名置換から守る)。
        if (c == '@' || c == ':' || c == '$') return false;
        return !(c == '_' || char.IsLetterOrDigit(c));
    }

    private static SqlToken[] TokensArray(string sql)
    {
        var list = SqlTokenizer.Tokenize(sql);
        var arr = new SqlToken[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            arr[i] = list[i];
        }
        return arr;
    }

    private static IReadOnlyList<SqlToken> EquatableArrayToList(EquatableArray<SqlToken> tokens)
    {
        var arr = new SqlToken[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            arr[i] = tokens[i];
        }
        return arr;
    }

    /// <summary>
    /// QueryMethodParser が SnakeCase で展開済の SELECT 列リストを、 新しい命名規約での列リストに差し替える。
    /// 旧列名のシーケンス ("a, b, c") を新列名のシーケンス ("A, B, C") で置換する単純な完全一致置換で十分。
    /// 手書き列リストは旧列名のシーケンスと一致しない (=列名は SnakeCase 規約に由来しない) ため触らない。
    /// </summary>
    private static string ReplaceExpandedColumnList(string sql, EntityShapeModel prev, EntityShapeModel next)
    {
        if (prev.Columns.Length == 0 || next.Columns.Length == 0) return sql;
        if (prev.Columns.Length != next.Columns.Length) return sql;

        var prevList = JoinColumnNames(prev);
        var nextList = JoinColumnNames(next);
        if (prevList == nextList) return sql;

        var idx = sql.IndexOf(prevList, System.StringComparison.Ordinal);
        if (idx < 0) return sql;
        return sql.Substring(0, idx) + nextList + sql.Substring(idx + prevList.Length);
    }

    private static string JoinColumnNames(EntityShapeModel entity)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(entity.Columns[i].ColumnName);
        }
        return sb.ToString();
    }

    private static EquatableArray<DiagnosticInfo> RecomputePlaceholderDiagnostics(QueryMethodModel method, EquatableArray<DiagnosticInfo> existing)
    {
        // SnakeCase 以外で再計算する: 元の diagnostics から NULL004/NULL005 のみ除去し、
        // 新しい SqlName ベースで生成し直して連結する。 NULL007/NULL010 等は SqlName に依存しない
        if (string.IsNullOrWhiteSpace(method.Sql))
        {
            return existing;
        }

        var preserved = new List<DiagnosticInfo>(existing.Length);
        for (var i = 0; i < existing.Length; i++)
        {
            var id = existing[i].Descriptor.Id;
            if (id == "NULL004" || id == "NULL005")
            {
                continue;
            }
            preserved.Add(existing[i]);
        }

        // N-4: cache 済 token を使う (SnakeCase 以外で SQL が書き換わった場合は newMethod.SqlTokens に更新済)
        var placeholders = method.SqlTokens.Length > 0
            ? new HashSet<string>(SqlTokenizer.ExtractPlaceholderNames(EquatableArrayToList(method.SqlTokens)))
            : new HashSet<string>(SqlTokenizer.ExtractPlaceholderNames(method.Sql));
        if (placeholders.Count == 0)
        {
            return preserved.Count == 0
                ? EquatableArray<DiagnosticInfo>.Empty
                : new EquatableArray<DiagnosticInfo>(preserved.ToArray());
        }

        var matched = new HashSet<string>();
        foreach (var p in method.Parameters)
        {
            if (p.Kind == ParameterKind.Poco)
            {
                foreach (var prop in p.ExpandedProperties)
                {
                    matched.Add(prop.SqlName);
                }
            }
            else if (placeholders.Contains(p.Name))
            {
                matched.Add(p.Name);
            }
        }

        // NULL004: 未一致の placeholder
        foreach (var ph in placeholders)
        {
            if (matched.Contains(ph))
            {
                continue;
            }
            preserved.Add(new DiagnosticInfo(
                NullcoDiagnostics.Null004PlaceholderUnmatched,
                method.Location,
                new EquatableArray<string>(new[] { ph })));
        }

        // NULL005: 未使用のパラメータ (Scalar / Poco)
        foreach (var p in method.Parameters)
        {
            switch (p.Kind)
            {
                case ParameterKind.Scalar:
                    if (!placeholders.Contains(p.Name))
                    {
                        preserved.Add(new DiagnosticInfo(
                            NullcoDiagnostics.Null005ParameterUnused,
                            method.Location,
                            new EquatableArray<string>(new[] { p.Name })));
                    }
                    break;
                case ParameterKind.Poco:
                    if (p.ExpandedProperties.Length == 0)
                    {
                        preserved.Add(new DiagnosticInfo(
                            NullcoDiagnostics.Null005ParameterUnused,
                            method.Location,
                            new EquatableArray<string>(new[] { p.Name })));
                    }
                    break;
            }
        }

        return preserved.Count == 0
            ? EquatableArray<DiagnosticInfo>.Empty
            : new EquatableArray<DiagnosticInfo>(preserved.ToArray());
    }
}
