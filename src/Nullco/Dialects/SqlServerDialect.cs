using System.Data;

namespace Nullco.Dialects;

// v3.1 H-6: SqlServer 2012+ を主対象とした Dialect 実装。
// ページングは OFFSET ... ROWS FETCH NEXT ... ROWS ONLY (ORDER BY 必須) を採用する。
// SQL Server 2008 以下までの互換性が必要な場合は TOP + ROW_NUMBER() 実装も考えられるが、
// 2026 時点で 2008 はメインストリーム/拡張サポート共に終了済のため本実装では採用しない。
internal sealed class SqlServerDialect : IDialect
{
    public static readonly SqlServerDialect Instance = new();

    private SqlServerDialect() { }

    public string ParameterPrefix => "@";

    public string SystemName => "mssql";

    public string QuoteIdentifier(string identifier) => "[" + identifier + "]";

    public string FormatLimitClause(string limitExpression, string offsetExpression) =>
        "\"OFFSET \" + " + offsetExpression + " + \" ROWS FETCH NEXT \" + " + limitExpression + " + \" ROWS ONLY\"";

    // v3.4 hotfix-A: SqlServer は derived table alias の前に AS を許容するため既存挙動を維持。
    public bool SubqueryAliasUsesAs => true;

    public TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false)
    {
        if (isEnum)
        {
            // enum underlying narrowing は emit 側 (ReaderMappingEmitter / ParameterBindingEmitter) が
            // EnumUnderlyingTypeFullName を参照して Get/Cast を出し分ける。 ここでは int (DbType.Int32) を既定とする。
            return new TypeMapping(DbType.Int32, "int", TypeStorageKind.IntegerStored);
        }

        return clrTypeFullName switch
        {
            "bool" or "System.Boolean" => new TypeMapping(DbType.Boolean, "bit", TypeStorageKind.Native),
            "byte" or "System.Byte" => new TypeMapping(DbType.Byte, "tinyint", TypeStorageKind.Native),
            "short" or "System.Int16" => new TypeMapping(DbType.Int16, "smallint", TypeStorageKind.Native),
            "int" or "System.Int32" => new TypeMapping(DbType.Int32, "int", TypeStorageKind.Native),
            "long" or "System.Int64" => new TypeMapping(DbType.Int64, "bigint", TypeStorageKind.Native),
            "float" or "System.Single" => new TypeMapping(DbType.Single, "real", TypeStorageKind.Native),
            "double" or "System.Double" => new TypeMapping(DbType.Double, "float", TypeStorageKind.Native),
            "decimal" or "System.Decimal" => new TypeMapping(DbType.Decimal, "decimal", TypeStorageKind.Native),
            "string" or "System.String" => new TypeMapping(DbType.String, "nvarchar", TypeStorageKind.Native),
            // char は既存 Sqlite と同じ TextStored 戦略を維持 (固定長 nchar(1) として bind)。
            "char" or "System.Char" => new TypeMapping(DbType.StringFixedLength, "nchar(1)", TypeStorageKind.TextStored),
            "System.DateTime" => new TypeMapping(DbType.DateTime2, "datetime2", TypeStorageKind.Native),
            "System.DateTimeOffset" => new TypeMapping(DbType.DateTimeOffset, "datetimeoffset", TypeStorageKind.Native),
            // DateOnly / TimeOnly は v2 H-8 で確立した TextStored 経路を維持し、 既存 emit 経路と互換させる。
            "System.DateOnly" => new TypeMapping(DbType.Date, "date", TypeStorageKind.TextStored),
            "System.TimeOnly" => new TypeMapping(DbType.Time, "time", TypeStorageKind.TextStored),
            "System.Guid" => new TypeMapping(DbType.Guid, "uniqueidentifier", TypeStorageKind.Native),
            "byte[]" or "System.Byte[]" => new TypeMapping(DbType.Binary, "varbinary(max)", TypeStorageKind.BlobStored),
            _ => new TypeMapping(DbType.Object, string.Empty, TypeStorageKind.Native),
        };
    }
}
