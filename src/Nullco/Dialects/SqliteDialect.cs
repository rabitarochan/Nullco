using System.Data;

namespace Nullco.Dialects;

internal sealed class SqliteDialect : IDialect
{
    public static readonly SqliteDialect Instance = new();

    private SqliteDialect() { }

    public string ParameterPrefix => "@";

    public string SystemName => "sqlite";

    public string QuoteIdentifier(string identifier) => "[" + identifier + "]";

    public string FormatLimitClause(string limitExpression, string offsetExpression) =>
        "\"LIMIT \" + " + limitExpression + " + \" OFFSET \" + " + offsetExpression;

    // v3.4 hotfix-A: Sqlite は derived table alias の前に AS を許容するため既存挙動を維持。
    public bool SubqueryAliasUsesAs => true;

    public TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false)
    {
        if (isEnum) return new TypeMapping(DbType.Int64, "INTEGER", TypeStorageKind.IntegerStored);

        return clrTypeFullName switch
        {
            "bool" or "System.Boolean" => new TypeMapping(DbType.Int64, "INTEGER", TypeStorageKind.IntegerStored),
            "byte" or "System.Byte" => new TypeMapping(DbType.Int64, "INTEGER", TypeStorageKind.Native),
            "short" or "System.Int16" => new TypeMapping(DbType.Int64, "INTEGER", TypeStorageKind.Native),
            "int" or "System.Int32" => new TypeMapping(DbType.Int64, "INTEGER", TypeStorageKind.Native),
            "long" or "System.Int64" => new TypeMapping(DbType.Int64, "INTEGER", TypeStorageKind.Native),
            "float" or "System.Single" => new TypeMapping(DbType.Double, "REAL", TypeStorageKind.Native),
            "double" or "System.Double" => new TypeMapping(DbType.Double, "REAL", TypeStorageKind.Native),
            "decimal" or "System.Decimal" => new TypeMapping(DbType.String, "TEXT", TypeStorageKind.TextStored),
            "string" or "System.String" => new TypeMapping(DbType.String, "TEXT", TypeStorageKind.Native),
            "char" or "System.Char" => new TypeMapping(DbType.String, "TEXT", TypeStorageKind.TextStored),
            "System.DateTime" => new TypeMapping(DbType.String, "TEXT", TypeStorageKind.TextStored),
            "System.DateTimeOffset" => new TypeMapping(DbType.String, "TEXT", TypeStorageKind.TextStored),
            "System.DateOnly" => new TypeMapping(DbType.String, "TEXT", TypeStorageKind.TextStored),
            "System.TimeOnly" => new TypeMapping(DbType.String, "TEXT", TypeStorageKind.TextStored),
            "System.Guid" => new TypeMapping(DbType.String, "TEXT", TypeStorageKind.TextStored),
            "byte[]" or "System.Byte[]" => new TypeMapping(DbType.Binary, "BLOB", TypeStorageKind.BlobStored),
            _ => new TypeMapping(DbType.Object, string.Empty, TypeStorageKind.Native),
        };
    }
}
