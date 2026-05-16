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
    [InlineData("SqlServer")]
    [InlineData("sqlserver")]
    [InlineData("PostgreSql")]
    [InlineData("postgresql")]
    [InlineData("MySql")]
    [InlineData("mysql")]
    public void Resolve_returns_DefaultDialect_for_known_stub_names(string name)
    {
        var dialect = DialectRegistry.Resolve(name);

        Assert.Same(DefaultDialect.Instance, dialect);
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
