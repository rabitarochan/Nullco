namespace Nullco.Dialects;

internal sealed class DefaultDialect : IDialect
{
    public static readonly DefaultDialect Instance = new();

    private DefaultDialect() { }

    public string ParameterPrefix => "@";

    public string QuoteIdentifier(string identifier) => identifier;

    public string FormatLimit(int? limit, int? offset)
    {
        if (limit is null && offset is null) return string.Empty;
        if (limit is null) return "OFFSET " + offset;
        if (offset is null) return "LIMIT " + limit;
        return "LIMIT " + limit + " OFFSET " + offset;
    }

    public TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false) =>
        new(string.Empty, TypeStorageKind.Native);
}
