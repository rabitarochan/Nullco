using System.Data;

namespace Nullco.Dialects;

internal sealed class DefaultDialect : IDialect
{
    public static readonly DefaultDialect Instance = new();

    private DefaultDialect() { }

    public string ParameterPrefix => "@";

    public string SystemName => "other";

    public string QuoteIdentifier(string identifier) => identifier;

    public string FormatLimitClause(string limitExpression, string offsetExpression) =>
        "\"LIMIT \" + " + limitExpression + " + \" OFFSET \" + " + offsetExpression;

    public TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false) =>
        new(DbType.Object, string.Empty, TypeStorageKind.Native);
}
