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
            _ when string.Equals(name, "PostgreSql", StringComparison.OrdinalIgnoreCase) => DefaultDialect.Instance,
            _ when string.Equals(name, "MySql", StringComparison.OrdinalIgnoreCase) => DefaultDialect.Instance,
            _ when string.Equals(name, "Sqlite", StringComparison.OrdinalIgnoreCase) => SqliteDialect.Instance,
            _ => null,
        };
    }
}
