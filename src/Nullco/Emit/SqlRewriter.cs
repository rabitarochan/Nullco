using Nullco.Models;
using Nullco.Parsing;
using System;
using System.Collections.Generic;

namespace Nullco.Emit;

internal readonly record struct InClauseExpansion(
    string ParamName,
    int Position,
    int OriginalLength);

internal readonly record struct SqlRewriteResult(
    bool HasInClauseExpansion,
    EquatableArray<InClauseExpansion> Expansions);

internal static class SqlRewriter
{
    public static SqlRewriteResult Analyze(string sql, IEnumerable<ParameterModel> parameters)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return new SqlRewriteResult(false, EquatableArray<InClauseExpansion>.Empty);
        }

        var collectionParams = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in parameters)
        {
            if (p.Kind == ParameterKind.InClauseCollection)
            {
                collectionParams.Add(p.Name);
            }
        }

        if (collectionParams.Count == 0)
        {
            return new SqlRewriteResult(false, EquatableArray<InClauseExpansion>.Empty);
        }

        var list = new List<InClauseExpansion>();
        foreach (var m in SqlTokenizer.FindInClauseExpansions(sql))
        {
            if (!collectionParams.Contains(m.ParamName))
            {
                continue;
            }
            list.Add(new InClauseExpansion(m.ParamName, m.Position, m.Length));
        }

        if (list.Count == 0)
        {
            return new SqlRewriteResult(false, EquatableArray<InClauseExpansion>.Empty);
        }

        return new SqlRewriteResult(true, new EquatableArray<InClauseExpansion>(list.ToArray()));
    }
}
