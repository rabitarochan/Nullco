namespace Nullco.Dialects;

internal interface IDialect
{
    string ParameterPrefix { get; }

    // v3.3 PR#17 H-11: OpenTelemetry "db.system" 慣習に従う dialect 名 (sqlite / mssql / postgresql / oracle / other)。
    // emit 段で Activity の <c>db.system</c> tag に詰める。 慣習に無いものは "other" を返す。
    string SystemName { get; }

    string QuoteIdentifier(string identifier);

    // v3.1 N-7: dialect 固有の OFFSET/LIMIT C# 連結式を emit する。
    // 引数は生成コード内で runtime に評価される C# 式 (通常は __limit / __offset 変数名)、
    // 戻り値も C# 式文字列で、 SQL fragment を連結する形 (e.g. "\"LIMIT \" + __limit + \" OFFSET \" + __offset")。
    string FormatLimitClause(string limitExpression, string offsetExpression);

    // v3.4 hotfix-A: Page<T> の COUNT-wrap で subquery (derived table) alias の前に
    // AS keyword を出すかどうかを dialect 単位で切り替える。
    // - true (Sqlite / SqlServer / PostgreSql / Default): "(subquery) AS __nullco_count_q" を emit する (既存挙動)。
    // - false (Oracle): "(subquery) __nullco_count_q" を emit する。
    //   Oracle は table alias の AS を許容するが、 subquery alias は AS 不可 (ORA-03048)。
    // 既存 PageEmitTests は default = true 前提で書かれているため挙動非互換にならない。
    bool SubqueryAliasUsesAs { get; }

    TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false);
}
