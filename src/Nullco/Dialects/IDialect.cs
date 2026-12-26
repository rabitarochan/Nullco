namespace Nullco.Dialects;

internal interface IDialect
{
    string ParameterPrefix { get; }

    // v3.3 PR#17 H-11: OpenTelemetry "db.system" 慣習に従う dialect 名 (sqlite / mssql / postgresql / oracle / other)。
    // emit 段で Activity の <c>db.system</c> tag に詰める。 慣習に無いものは "other" を返す。
    string SystemName { get; }

    string QuoteIdentifier(string identifier);

    // dialect 固有の OFFSET/LIMIT 句を返す。 引数は SQL に書く値 (通常は @nullco_limit / @nullco_offset の parameter)。
    string FormatLimitClause(string limit, string offset);

    // v3.4 hotfix-A: Page<T> の COUNT-wrap で subquery (derived table) alias の前に
    // AS keyword を出すかどうかを dialect 単位で切り替える。
    // - true (Sqlite / SqlServer / PostgreSql / Default): "(subquery) AS __nullco_count_q" を emit する (既存挙動)。
    // - false (Oracle): "(subquery) __nullco_count_q" を emit する。
    //   Oracle は table alias の AS を許容するが、 subquery alias は AS 不可 (ORA-03048)。
    // 既存 PageEmitTests は default = true 前提で書かれているため挙動非互換にならない。
    bool SubqueryAliasUsesAs { get; }

    TypeMapping ResolveTypeMapping(string clrTypeFullName, bool isEnum = false);
}
