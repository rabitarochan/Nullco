namespace Nullco.Dialects;

internal sealed class DefaultDialect : IDialect
{
    public static readonly DefaultDialect Instance = new();

    private DefaultDialect() { }

    public string ParameterPrefix => "@";

    public string QuoteIdentifier(string identifier) => identifier;
}
