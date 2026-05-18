using System.Data;

namespace Nullco.Dialects;

// v3.1 H-6: PostgreSql 9.x+ / Npgsql を主対象とした Dialect 実装。
// - ParameterPrefix: ":name" 形式を emit する (PostgreSql/Npgsql で最も一般的な named placeholder)。
//   Npgsql は "@name" と "$1" (positional) も受理するが、 named placeholder で一貫した emit のため
//   ":" を採用する。 stored proc 既存資産で "$1" 形式が必要な場合は将来 NULL-xxxx で別途対応。
// - QuoteIdentifier: PostgreSql 標準の double-quote 識別子を採用。
//   識別子内の '"' エスケープは v3.1 範囲外 (SqlServer の '[' / ']' 内エスケープも同様、 必要なら別 PR)。
// - ページング: LIMIT/OFFSET 順序 (Sqlite と同形式)。
// - 数値型 narrowing: PostgreSql には tinyint がないため byte は smallint (int2) に格納する。
internal sealed class PostgreSqlDialect : IDialect
{
    public static readonly PostgreSqlDialect Instance = new();

    private PostgreSqlDialect() { }

    public string ParameterPrefix => ":";

    public string SystemName => "postgresql";

    public string QuoteIdentifier(string identifier) => "\"" + identifier + "\"";

    public string FormatLimitClause(string limitExpression, string offsetExpression) =>
        "\"LIMIT \" + " + limitExpression + " + \" OFFSET \" + " + offsetExpression;

    // v3.4 hotfix-A: PostgreSql は derived table alias の AS を必須化しているため必ず AS を出す。
    public bool SubqueryAliasUsesAs => true;

    public TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false)
    {
        if (isEnum)
        {
            // enum underlying narrowing は emit 側 (ReaderMappingEmitter / ParameterBindingEmitter) が
            // EnumUnderlyingTypeFullName を参照して Get/Cast を出し分ける。 ここでは int (DbType.Int32) を既定とする。
            return new TypeMapping(DbType.Int32, "integer", TypeStorageKind.IntegerStored);
        }

        return clrTypeFullName switch
        {
            "bool" or "System.Boolean" => new TypeMapping(DbType.Boolean, "boolean", TypeStorageKind.Native),
            // PostgreSql には tinyint がないため smallint (int2) に narrowing する。
            "byte" or "System.Byte" => new TypeMapping(DbType.Int16, "smallint", TypeStorageKind.Native),
            "short" or "System.Int16" => new TypeMapping(DbType.Int16, "smallint", TypeStorageKind.Native),
            "int" or "System.Int32" => new TypeMapping(DbType.Int32, "integer", TypeStorageKind.Native),
            "long" or "System.Int64" => new TypeMapping(DbType.Int64, "bigint", TypeStorageKind.Native),
            "float" or "System.Single" => new TypeMapping(DbType.Single, "real", TypeStorageKind.Native),
            "double" or "System.Double" => new TypeMapping(DbType.Double, "double precision", TypeStorageKind.Native),
            "decimal" or "System.Decimal" => new TypeMapping(DbType.Decimal, "numeric", TypeStorageKind.Native),
            "string" or "System.String" => new TypeMapping(DbType.String, "text", TypeStorageKind.Native),
            // char は既存 Sqlite / SqlServer と同じ TextStored 戦略を維持。
            "char" or "System.Char" => new TypeMapping(DbType.StringFixedLength, "char(1)", TypeStorageKind.TextStored),
            "System.DateTime" => new TypeMapping(DbType.DateTime, "timestamp", TypeStorageKind.Native),
            // PostgreSql は timestamptz を Native 持ちできるのが Sqlite との大きな違い。
            "System.DateTimeOffset" => new TypeMapping(DbType.DateTimeOffset, "timestamptz", TypeStorageKind.Native),
            // DateOnly / TimeOnly は v2 H-8 で確立した TextStored 経路を維持し、 既存 emit 経路と互換させる。
            "System.DateOnly" => new TypeMapping(DbType.Date, "date", TypeStorageKind.TextStored),
            "System.TimeOnly" => new TypeMapping(DbType.Time, "time", TypeStorageKind.TextStored),
            // PostgreSql は Guid を uuid として Native 持ちできる (Sqlite と違う重要点)。
            "System.Guid" => new TypeMapping(DbType.Guid, "uuid", TypeStorageKind.Native),
            "byte[]" or "System.Byte[]" => new TypeMapping(DbType.Binary, "bytea", TypeStorageKind.BlobStored),
            _ => new TypeMapping(DbType.Object, string.Empty, TypeStorageKind.Native),
        };
    }
}
