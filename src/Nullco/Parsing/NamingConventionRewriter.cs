using Nullco.Dialects;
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
    /// <param name="defaultDialect">Repository に [NullcoDialect] が無いときの dialect (MSBuild の NullcoDialect)。</param>
    public static RawQueryMethod Rewrite(RawQueryMethod raw, NamingConventionKind kind, bool isCustomNaming = false, string? defaultDialect = null)
    {
        if (isCustomNaming)
        {
            // 独自の規約の名前は実行時に決まる。 [NullcoQuery] の SQL は、 列名を利用者が書くため * も展開しない
            return raw.Derivation is null
                ? raw.UnexpandedSql is { } original ? raw with { Method = WithSql(raw.Method, original), UnexpandedSql = null } : raw
                : DeriveSql(raw, kind, isCustomNaming: true, defaultDialect);
        }

        if (kind == NamingConventionKind.SnakeCase)
        {
            return raw.ContainingDialectName is null && defaultDialect is not null ? DeriveSql(raw, kind, isCustomNaming: false, defaultDialect) : raw;
        }

        var method = raw.Method;

        // Entity columns: explicit があれば優先、 無ければ MemberName から再生成
        var newEntity = method.Entity is { } entity ? Rename(entity, kind) : (EntityShapeModel?)null;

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
                newProps[j] = prop with { SqlName = newSqlName };
            }
            newParameters[i] = p with { ExpandedProperties = new EquatableArray<PocoPropertyBinding>(newProps) };
        }

        // SELECT * は新しい列名で展開し直す
        var newMethod = method with { Entity = newEntity, Parameters = new EquatableArray<ParameterModel>(newParameters) };
        if (raw.Derivation is null && raw.UnexpandedSql is { } unexpanded && newEntity is { } shape)
        {
            newMethod = WithSql(newMethod, SelectProjectionAnalyzer.ExpandSelectStar(unexpanded, shape));
        }
        raw = DeriveSql(raw with { Method = newMethod }, kind, isCustomNaming: false, defaultDialect);
        newMethod = raw.Method;

        // 命名規約変更により NLC004/NLC005 のマッチング結果が変わるため再計算
        var newDiagnostics = RecomputePlaceholderDiagnostics(newMethod, raw.BindDiagnostics);

        return raw with { Method = newMethod, BindDiagnostics = newDiagnostics };
    }

    /// <summary>メソッド名からの SQL を、 確定した命名規則と dialect で組み立て直す。 引数との対応は変わらない。</summary>
    private static RawQueryMethod DeriveSql(RawQueryMethod raw, NamingConventionKind kind, bool isCustomNaming, string? defaultDialect)
    {
        if (raw.Derivation is not { } source)
        {
            return raw;
        }
        var derived = MethodNameQueryParser.TryParse(
            raw.Method.MethodName,
            source.Parameters.ToArray(),
            isCustomNaming ? source.Entity : Rename(source.Entity, kind),
            kind,
            DialectRegistry.Resolve(raw.ContainingDialectName ?? defaultDialect) ?? DefaultDialect.Instance,
            source.EntityClassName,
            out _,
            out _,
            isCustomNaming);
        return derived is null ? raw : raw with { Method = WithSql(raw.Method, derived.Value.Sql) };
    }

    private static EntityShapeModel Rename(EntityShapeModel entity, NamingConventionKind kind)
    {
        var columns = new EntityColumnBinding[entity.Columns.Length];
        for (var i = 0; i < columns.Length; i++)
        {
            var column = entity.Columns[i];
            columns[i] = column with { ColumnName = column.ExplicitColumnName ?? NamingConvention.Convert(kind, column.MemberName) };
        }
        return entity with { Columns = new EquatableArray<EntityColumnBinding>(columns) };
    }

    private static QueryMethodModel WithSql(QueryMethodModel method, string sql)
        => sql == method.Sql ? method : method with { Sql = sql, SqlTokens = new EquatableArray<SqlToken>(TokensArray(sql)) };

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

    private static EquatableArray<DiagnosticInfo> RecomputePlaceholderDiagnostics(QueryMethodModel method, EquatableArray<DiagnosticInfo> existing)
    {
        // SnakeCase 以外で再計算する: 元の diagnostics から NLC004/NLC005 のみ除去し、
        // 新しい SqlName ベースで生成し直して連結する。 NLC007/NLC010 等は SqlName に依存しない
        if (string.IsNullOrWhiteSpace(method.Sql))
        {
            return existing;
        }

        var preserved = new List<DiagnosticInfo>(existing.Length);
        for (var i = 0; i < existing.Length; i++)
        {
            var id = existing[i].Descriptor.Id;
            if (id == "NLC004" || id == "NLC005")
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

        // NLC004: 未一致の placeholder
        foreach (var ph in placeholders)
        {
            if (matched.Contains(ph))
            {
                continue;
            }
            preserved.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc004PlaceholderUnmatched,
                method.Location,
                new EquatableArray<string>(new[] { ph })));
        }

        // NLC005: 未使用のパラメータ (Scalar / Poco)
        foreach (var p in method.Parameters)
        {
            switch (p.Kind)
            {
                case ParameterKind.Scalar:
                    if (!placeholders.Contains(p.Name))
                    {
                        preserved.Add(new DiagnosticInfo(
                            NullcoDiagnostics.Nlc005ParameterUnused,
                            method.Location,
                            new EquatableArray<string>(new[] { p.Name })));
                    }
                    break;
                case ParameterKind.Poco:
                    if (p.ExpandedProperties.Length == 0)
                    {
                        preserved.Add(new DiagnosticInfo(
                            NullcoDiagnostics.Nlc005ParameterUnused,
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
