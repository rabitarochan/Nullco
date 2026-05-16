namespace Nullco.Dialects;

internal interface IDialect
{
    string ParameterPrefix { get; }

    string QuoteIdentifier(string identifier);

    string FormatLimit(int? limit, int? offset);

    TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false);
}
