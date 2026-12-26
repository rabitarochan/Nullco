using System;
using System.Globalization;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

internal static class AggregateSql
{
    public static async ValueTask<long> CountAsync<T>(DbSession session, EntityMapping<T> mapping, Criteria? criteria)
        where T : class
    {
        var sql = session.Sql().Append("SELECT COUNT(*) FROM ").Append(session.Dialect.QuoteTable(mapping.Schema, mapping.Table));
        QueryRenderer.AppendWhere(sql, mapping, criteria);
        return Convert.ToInt64(await session.ScalarAsync(sql).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }
}
