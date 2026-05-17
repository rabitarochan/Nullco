using System;

namespace Nullco.Dialects;

internal static class DialectRegistry
{
    public static IDialect? Resolve(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return DefaultDialect.Instance;
        }

        return name switch
        {
            _ when string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase) => DefaultDialect.Instance,
            _ when string.Equals(name, "SqlServer", StringComparison.OrdinalIgnoreCase) => SqlServerDialect.Instance,
            // v3.1 PR#7: "PostgreSql" / "Postgres" (CTO 軽微判断による別名) は同 instance に解決。
            _ when string.Equals(name, "PostgreSql", StringComparison.OrdinalIgnoreCase) => PostgreSqlDialect.Instance,
            _ when string.Equals(name, "Postgres", StringComparison.OrdinalIgnoreCase) => PostgreSqlDialect.Instance,
            _ when string.Equals(name, "MySql", StringComparison.OrdinalIgnoreCase) => DefaultDialect.Instance,
            _ when string.Equals(name, "Sqlite", StringComparison.OrdinalIgnoreCase) => SqliteDialect.Instance,
            // v3.1 PR#8: Oracle 12c+ 本格 dialect 解決。
            _ when string.Equals(name, "Oracle", StringComparison.OrdinalIgnoreCase) => OracleDialect.Instance,
            _ => null,
        };
    }
}
