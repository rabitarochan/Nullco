using System.Data;

namespace Nullco.Dialects;

internal sealed class DefaultDialect : IDialect
{
    public static readonly DefaultDialect Instance = new();

    private DefaultDialect() { }

    public string ParameterPrefix => "@";

    public string SystemName => "other";

    public string QuoteIdentifier(string identifier) => identifier;

    public string FormatLimitClause(string limit, string offset) =>
        "LIMIT " + limit + " OFFSET " + offset;

    // v3.4 hotfix-A: ANSI 標準は subquery alias の前に AS を許容するため、
    // 既知でない dialect は AS ありの保守的 default を採用する。
    public bool SubqueryAliasUsesAs => true;

    public TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false) =>
        isEnum ? new(DbType.Int32, "INTEGER", TypeStorageKind.IntegerStored) : new(DbType.Object, string.Empty, TypeStorageKind.Native);
}
