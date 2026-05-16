namespace Nullco.Dialects;

internal sealed class SqliteDialect : IDialect
{
    public static readonly SqliteDialect Instance = new();

    private SqliteDialect() { }

    public string ParameterPrefix => "@";

    public string QuoteIdentifier(string identifier) => "[" + identifier + "]";

    public string FormatLimit(int? limit, int? offset)
    {
        if (limit is null && offset is null) return string.Empty;
        if (offset is null) return "LIMIT " + limit;
        var limitPart = limit?.ToString() ?? "-1";
        return "LIMIT " + limitPart + " OFFSET " + offset;
    }

    public TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false)
    {
        if (isEnum) return new TypeMapping("INTEGER", TypeStorageKind.IntegerStored);

        return clrTypeFullName switch
        {
            "bool" or "System.Boolean" => new TypeMapping("INTEGER", TypeStorageKind.IntegerStored),
            "byte" or "System.Byte" => new TypeMapping("INTEGER", TypeStorageKind.Native),
            "short" or "System.Int16" => new TypeMapping("INTEGER", TypeStorageKind.Native),
            "int" or "System.Int32" => new TypeMapping("INTEGER", TypeStorageKind.Native),
            "long" or "System.Int64" => new TypeMapping("INTEGER", TypeStorageKind.Native),
            "float" or "System.Single" => new TypeMapping("REAL", TypeStorageKind.Native),
            "double" or "System.Double" => new TypeMapping("REAL", TypeStorageKind.Native),
            "decimal" or "System.Decimal" => new TypeMapping("TEXT", TypeStorageKind.TextStored),
            "string" or "System.String" => new TypeMapping("TEXT", TypeStorageKind.Native),
            "char" or "System.Char" => new TypeMapping("TEXT", TypeStorageKind.TextStored),
            "System.DateTime" => new TypeMapping("TEXT", TypeStorageKind.TextStored),
            "System.DateTimeOffset" => new TypeMapping("TEXT", TypeStorageKind.TextStored),
            "System.DateOnly" => new TypeMapping("TEXT", TypeStorageKind.TextStored),
            "System.TimeOnly" => new TypeMapping("TEXT", TypeStorageKind.TextStored),
            "System.Guid" => new TypeMapping("TEXT", TypeStorageKind.TextStored),
            "byte[]" or "System.Byte[]" => new TypeMapping("BLOB", TypeStorageKind.BlobStored),
            _ => new TypeMapping(string.Empty, TypeStorageKind.Native),
        };
    }
}
