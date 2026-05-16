namespace Nullco.Dialects;

internal interface IDialect
{
    string ParameterPrefix { get; }

    string QuoteIdentifier(string identifier);
}
