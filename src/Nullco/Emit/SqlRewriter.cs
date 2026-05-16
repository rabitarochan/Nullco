using Nullco.Models;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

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
    // IN ( @name ) を検出 (大文字小文字無視、可変空白許容)
    private static readonly Regex InClauseRegex = new(
        @"\bIN\s*\(\s*@([A-Za-z_][A-Za-z0-9_]*)\s*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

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
        foreach (Match m in InClauseRegex.Matches(sql))
        {
            var paramName = m.Groups[1].Value;
            if (!collectionParams.Contains(paramName))
            {
                continue;
            }
            list.Add(new InClauseExpansion(paramName, m.Index, m.Length));
        }

        if (list.Count == 0)
        {
            return new SqlRewriteResult(false, EquatableArray<InClauseExpansion>.Empty);
        }

        return new SqlRewriteResult(true, new EquatableArray<InClauseExpansion>(list.ToArray()));
    }
}
