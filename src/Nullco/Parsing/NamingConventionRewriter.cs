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
    {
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
