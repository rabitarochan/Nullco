using Nullco.Models;
using Nullco.Parsing;
using System;
using System.Collections.Generic;

namespace Nullco.Emit;

internal readonly record struct InClauseExpansion(
    string ParamName,
    int Position,
    int OriginalLength);

internal readonly record struct StructuralFragmentReplacement(
    string ParamName,
    int Position,
    int OriginalLength);

internal readonly record struct SqlRewriteResult(
    bool HasInClauseExpansion,
    EquatableArray<InClauseExpansion> Expansions,
    bool HasStructuralFragment,
    EquatableArray<StructuralFragmentReplacement> StructuralFragments,
    bool HasDynamicWhere = false)
{
    public SqlRewriteResult(bool HasInClauseExpansion, EquatableArray<InClauseExpansion> Expansions)
        : this(HasInClauseExpansion, Expansions, false, EquatableArray<StructuralFragmentReplacement>.Empty)
    {
    }
}

internal static class SqlRewriter
{
    public static SqlRewriteResult Analyze(string sql, IEnumerable<ParameterModel> parameters)
        => Analyze(sql, string.IsNullOrEmpty(sql) ? System.Array.Empty<SqlToken>() : SqlTokenizer.Tokenize(sql), parameters);

    // N-4: tokenize 済の token 列を受けるオーバーロード。 QueryMethodModel.SqlTokens に
    // キャッシュされた列を流用するため caller (MethodEmitter) はこちらを優先呼び出しする。
    public static SqlRewriteResult Analyze(string sql, IReadOnlyList<SqlToken> sqlTokens, IEnumerable<ParameterModel> parameters)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return new SqlRewriteResult(false, EquatableArray<InClauseExpansion>.Empty, false, EquatableArray<StructuralFragmentReplacement>.Empty);
        }

        var collectionParams = new HashSet<string>(StringComparer.Ordinal);
        var structuralParams = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in parameters)
        {
            if (p.IsStructuralFragment)
            {
                structuralParams.Add(p.Name);
            }
            else if (p.Kind == ParameterKind.InClauseCollection)
            {
                collectionParams.Add(p.Name);
            }
        }

        var inClauseList = new List<InClauseExpansion>();
        if (collectionParams.Count > 0)
        {
            foreach (var m in SqlTokenizer.FindInClauseExpansions(sqlTokens))
            {
                if (!collectionParams.Contains(m.ParamName))
                {
                    continue;
                }
                inClauseList.Add(new InClauseExpansion(m.ParamName, m.Position, m.Length));
            }
        }

        var structuralList = new List<StructuralFragmentReplacement>();
        if (structuralParams.Count > 0)
        {
            foreach (var m in SqlTokenizer.FindStructuralPlaceholders(sqlTokens))
            {
                if (!structuralParams.Contains(m.Name))
                {
                    continue;
                }
                structuralList.Add(new StructuralFragmentReplacement(m.Name, m.Position, m.Length));
            }
        }

        var hasIn = inClauseList.Count > 0;
        var hasStruct = structuralList.Count > 0;
        // v3.2 PR#13: 動的 WHERE {{if}} の存在判定。 SqlTokenizer は {{ を含めて Other token として
        // 流すため、 構造的 placeholder ({@name}) と被らない高速判定として DynamicSqlParser に委ねる。
        var hasDynamicWhere = DynamicSqlParser.ContainsDynamicSyntax(sql);
        return new SqlRewriteResult(
            hasIn,
            hasIn ? new EquatableArray<InClauseExpansion>(inClauseList.ToArray()) : EquatableArray<InClauseExpansion>.Empty,
            hasStruct,
            hasStruct ? new EquatableArray<StructuralFragmentReplacement>(structuralList.ToArray()) : EquatableArray<StructuralFragmentReplacement>.Empty,
            hasDynamicWhere);
    }
}
