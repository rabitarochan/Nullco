using System.Data;

namespace Nullco.Dialects;

// v3.1 H-6: Oracle 12c+ / ODP.NET を主対象とした Dialect 実装。
// - ParameterPrefix: ":name" 形式を emit する (Oracle / ODP.NET の named placeholder 標準)。
// - QuoteIdentifier: Oracle の double-quote 識別子を採用。
//   Oracle は quote 無し識別子を大文字に正規化、 quote ありは大文字小文字保持。
//   既存 Nullco の column 名は SnakeCase が default で全小文字、 quote ありで明示的に保持する戦略。
//   識別子内の '"' エスケープは v3.1 範囲外 (他 dialect と同様、 必要なら別 PR)。
// - ページング: Oracle 12c+ の OFFSET ... ROWS FETCH NEXT ... ROWS ONLY 構文 (SqlServer と同構造)。
//   Oracle 11g 以下ならば ROWNUM ベースの実装余地もある (副問い合わせで rn を採番し WHERE rn BETWEEN ...
//   とする旧来パターン) が、 2026 時点で 11g はサポート終了済のため本実装では採用しない。
// - 型マッピング: ODP.NET 固有 API (OracleDbType.Raw 等) は ADO.NET 抽象に乗っているため使えず、
//   System.Data.DbType と NUMBER(precision) / VARCHAR2 / TIMESTAMP / RAW(16) などの SQL 型名で表現。
//   boolean は 23c 以降で native、 それ以前は NUMBER(1) で代替する戦略 (CTO 軽微判断)。
internal sealed class OracleDialect : IDialect
{
    public static readonly OracleDialect Instance = new();

    private OracleDialect() { }

    public string ParameterPrefix => ":";

    public string SystemName => "oracle";

    public string QuoteIdentifier(string identifier) => "\"" + identifier + "\"";

    public string FormatLimitClause(string limitExpression, string offsetExpression) =>
        "\"OFFSET \" + " + offsetExpression + " + \" ROWS FETCH NEXT \" + " + limitExpression + " + \" ROWS ONLY\"";

    // v3.4 hotfix-A: Oracle は subquery (derived table) alias の前に AS を許容しない (ORA-03048)。
    // 例: SELECT COUNT(*) FROM (...) AS __nullco_count_q は invalid。
    //     "AS" を省いた SELECT COUNT(*) FROM (...) __nullco_count_q を emit するため false を返す。
    // table alias (SELECT ... FROM users u) の AS 省略とは別判定だが、 generator が出すのは
    // subquery alias のみのため hotfix としては false 一択で済む。
    public bool SubqueryAliasUsesAs => false;

    public TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false)
    {
        if (isEnum)
        {
            // enum underlying narrowing は emit 側 (ReaderMappingEmitter / ParameterBindingEmitter) が
            // EnumUnderlyingTypeFullName を参照して Get/Cast を出し分ける。 ここでは int (DbType.Int32) を既定とする。
            return new TypeMapping(DbType.Int32, "NUMBER(10)", TypeStorageKind.IntegerStored);
        }

        return clrTypeFullName switch
        {
            // Oracle 23c 未満は native boolean なし、 NUMBER(1) で代替 (CTO 軽微判断)。
            "bool" or "System.Boolean" => new TypeMapping(DbType.Boolean, "NUMBER(1)", TypeStorageKind.Native),
            // 整数型は NUMBER(precision) で narrowing。
            "byte" or "System.Byte" => new TypeMapping(DbType.Byte, "NUMBER(3)", TypeStorageKind.Native),
            "short" or "System.Int16" => new TypeMapping(DbType.Int16, "NUMBER(5)", TypeStorageKind.Native),
            "int" or "System.Int32" => new TypeMapping(DbType.Int32, "NUMBER(10)", TypeStorageKind.Native),
            "long" or "System.Int64" => new TypeMapping(DbType.Int64, "NUMBER(19)", TypeStorageKind.Native),
            "float" or "System.Single" => new TypeMapping(DbType.Single, "BINARY_FLOAT", TypeStorageKind.Native),
            "double" or "System.Double" => new TypeMapping(DbType.Double, "BINARY_DOUBLE", TypeStorageKind.Native),
            "decimal" or "System.Decimal" => new TypeMapping(DbType.Decimal, "NUMBER", TypeStorageKind.Native),
            // VARCHAR2 デフォルト最大長 4000 byte。
            "string" or "System.String" => new TypeMapping(DbType.String, "VARCHAR2(4000)", TypeStorageKind.Native),
            // char は既存 Sqlite/SqlServer/PostgreSql と同じ TextStored 戦略を維持。
            "char" or "System.Char" => new TypeMapping(DbType.StringFixedLength, "CHAR(1)", TypeStorageKind.TextStored),
            "System.DateTime" => new TypeMapping(DbType.DateTime, "TIMESTAMP", TypeStorageKind.Native),
            // Oracle は TIMESTAMP WITH TIME ZONE を Native 持ちできる (重要)。
            "System.DateTimeOffset" => new TypeMapping(DbType.DateTimeOffset, "TIMESTAMP WITH TIME ZONE", TypeStorageKind.Native),
            // DateOnly は v2 H-8 で確立した TextStored 経路を維持。 Oracle DATE は時刻部分も持つが、
            // TextStored は ISO 8601 文字列で保存するため互換。
            "System.DateOnly" => new TypeMapping(DbType.Date, "DATE", TypeStorageKind.TextStored),
            // Oracle に純粋な TIME 型なし、 INTERVAL DAY TO SECOND で代替し TextStored を維持。
            "System.TimeOnly" => new TypeMapping(DbType.Time, "INTERVAL DAY TO SECOND", TypeStorageKind.TextStored),
            // Guid は RAW(16) に保存する。 ODP.NET は Guid 型の parameter 値を拒否するため、 byte[] にして渡す。
            "System.Guid" => new TypeMapping(DbType.Binary, "RAW(16)", TypeStorageKind.BlobStored),
            "byte[]" or "System.Byte[]" => new TypeMapping(DbType.Binary, "BLOB", TypeStorageKind.BlobStored),
            _ => new TypeMapping(DbType.Object, string.Empty, TypeStorageKind.Native),
        };
    }
}
