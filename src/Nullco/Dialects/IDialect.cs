namespace Nullco.Dialects;

internal interface IDialect
{
    string ParameterPrefix { get; }

    string QuoteIdentifier(string identifier);

    // v3.1 N-7: dialect 固有の OFFSET/LIMIT C# 連結式を emit する。
    // 引数は生成コード内で runtime に評価される C# 式 (通常は __limit / __offset 変数名)、
    // 戻り値も C# 式文字列で、 SQL fragment を連結する形 (e.g. "\"LIMIT \" + __limit + \" OFFSET \" + __offset")。
    string FormatLimitClause(string limitExpression, string offsetExpression);

    TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false);
}
