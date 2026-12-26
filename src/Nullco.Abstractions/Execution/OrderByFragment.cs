using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace Nullco.Abstractions;

/// <summary>生成コード用。 <c>ORDER BY {@name}</c> に渡された文字列を検査する。</summary>
public static class OrderByFragment
{
    private static readonly ConcurrentDictionary<string, HashSet<string>> KnownColumns = new(StringComparer.Ordinal);

    /// <summary>
    /// 対応する列が無ければ warning を記録する。 SQL は変更しない。
    /// <paramref name="columns"/> と <paramref name="aggregateColumns"/> は改行区切りの列名。
    /// </summary>
    public static void WarnIfUnknown(ILogger? logger, string method, string? orderBy, string columns, string aggregateColumns = "")
    {
        if (logger is null || string.IsNullOrWhiteSpace(orderBy) || !logger.IsEnabled(LogLevel.Warning))
        {
            return;
        }
        var known = KnownColumns.GetOrAdd(columns + "\n" + aggregateColumns, static text => new HashSet<string>(text.Split('\n'), StringComparer.OrdinalIgnoreCase));
        var unknown = OrderByText.FindUnknown(orderBy!, known, out var unreadable);
        if (unknown.Count > 0)
        {
            logger.LogWarning("Nullco {Method}: ORDER BY uses '{Columns}', which is not a known column of the query", method, string.Join(", ", unknown));
        }
        if (unreadable.Count > 0)
        {
            logger.LogWarning("Nullco {Method}: ORDER BY contains '{Fragment}', which is not a plain column name. Never pass user input to this parameter", method, string.Join(", ", unreadable));
        }
    }
}
