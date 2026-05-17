using Nullco.Dialects;

namespace Nullco.Tests.Dialects;

public class DialectRegistryTests
{
    [Fact]
    public void Resolve_returns_DefaultDialect_when_name_is_null()
    {
        var dialect = DialectRegistry.Resolve(null);

        Assert.Same(DefaultDialect.Instance, dialect);
    }

    [Fact]
    public void Resolve_returns_DefaultDialect_when_name_is_empty()
    {
        var dialect = DialectRegistry.Resolve(string.Empty);

        Assert.Same(DefaultDialect.Instance, dialect);
    }

    [Fact]
    public void Resolve_returns_DefaultDialect_when_name_is_whitespace()
    {
        var dialect = DialectRegistry.Resolve("   ");

        Assert.Same(DefaultDialect.Instance, dialect);
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("default")]
    [InlineData("DEFAULT")]
    [InlineData("dEfAuLt")]
    public void Resolve_returns_DefaultDialect_for_Default_name_case_insensitive(string name)
    {
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(DefaultDialect.Instance, dialect);
    }

    [Theory]
    [InlineData("MySql")]
    [InlineData("mysql")]
    public void Resolve_returns_DefaultDialect_for_known_stub_names(string name)
    {
        // PR#7 時点で MySql はまだ本格実装前のため DefaultDialect に fall-back する。
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(DefaultDialect.Instance, dialect);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("postgresql")]
    [InlineData("POSTGRESQL")]
    [InlineData("PostgreSQL")]
    public void Resolve_PostgreSql_returns_PostgreSqlDialect_Instance(string name)
    {
        // v3.1 PR#7 H-6: PostgreSql は本格 dialect 解決。 大小区別なし。
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(PostgreSqlDialect.Instance, dialect);
    }

    [Theory]
    [InlineData("Postgres")]
    [InlineData("postgres")]
    [InlineData("POSTGRES")]
    public void Resolve_Postgres_alias_returns_PostgreSqlDialect_Instance(string name)
    {
        // v3.1 PR#7 (CTO 軽微判断): 別名 "Postgres" も同 instance に解決
        // (PostgreSql コミュニティで両表記が一般的)。
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(PostgreSqlDialect.Instance, dialect);
    }

    [Theory]
    [InlineData("SqlServer")]
    [InlineData("sqlserver")]
    [InlineData("SQLSERVER")]
    [InlineData("sQlServer")]
    public void Resolve_SqlServer_returns_SqlServerDialect_Instance(string name)
    {
        // v3.1 PR#6 H-6: SqlServer は本格 dialect 解決。
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(SqlServerDialect.Instance, dialect);
    }

    [Theory]
    [InlineData("Sqlite")]
    [InlineData("sqlite")]
    [InlineData("SQLITE")]
    public void Resolve_Sqlite_returns_SqliteDialect_Instance(string name)
    {
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(SqliteDialect.Instance, dialect);
    }

    [Theory]
    [InlineData("Oracle")]
    [InlineData("oracle")]
    [InlineData("ORACLE")]
    [InlineData("OrAcLe")]
    public void Resolve_Oracle_returns_OracleDialect_Instance(string name)
    {
        // v3.1 PR#8 H-6: Oracle は本格 dialect 解決。 大小区別なし。
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(OracleDialect.Instance, dialect);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("MariaDb")]
    public void Resolve_returns_null_for_unknown_names(string name)
    {
        var dialect = DialectRegistry.Resolve(name);

        Assert.Null(dialect);
    }
}
