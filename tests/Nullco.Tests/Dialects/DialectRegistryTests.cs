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
    [InlineData("PostgreSql")]
    [InlineData("postgresql")]
    [InlineData("MySql")]
    [InlineData("mysql")]
    public void Resolve_returns_DefaultDialect_for_known_stub_names(string name)
    {
        // PR#6 時点で PostgreSql / MySql は本格実装前のため DefaultDialect に fall-back する。
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(DefaultDialect.Instance, dialect);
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
    [InlineData("Unknown")]
    [InlineData("MariaDb")]
    public void Resolve_returns_null_for_unknown_names(string name)
    {
        var dialect = DialectRegistry.Resolve(name);

        Assert.Null(dialect);
    }
}
