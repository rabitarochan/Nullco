using Nullco.Dialects;

namespace Nullco.Tests.Dialects;

public class SqliteDialectTests
{
    [Fact]
    public void Sqlite_ParameterPrefix_is_at_sign()
    {
        var dialect = SqliteDialect.Instance;

        Assert.Equal("@", dialect.ParameterPrefix);
    }

    [Fact]
    public void Sqlite_QuoteIdentifier_wraps_in_brackets()
    {
        var dialect = SqliteDialect.Instance;

        Assert.Equal("[users]", dialect.QuoteIdentifier("users"));
        Assert.Equal("[user_name]", dialect.QuoteIdentifier("user_name"));
    }

    [Fact]
    public void Sqlite_FormatLimit_with_limit_only_returns_LIMIT_N()
    {
        var dialect = SqliteDialect.Instance;

        Assert.Equal("LIMIT 5", dialect.FormatLimit(5, null));
    }

    [Fact]
    public void Sqlite_FormatLimit_with_limit_and_offset_returns_LIMIT_N_OFFSET_M()
    {
        var dialect = SqliteDialect.Instance;

        Assert.Equal("LIMIT 5 OFFSET 10", dialect.FormatLimit(5, 10));
    }

    [Fact]
    public void Sqlite_FormatLimit_with_offset_only_uses_LIMIT_minus1()
    {
        var dialect = SqliteDialect.Instance;

        Assert.Equal("LIMIT -1 OFFSET 10", dialect.FormatLimit(null, 10));
    }

    [Fact]
    public void Sqlite_FormatLimit_with_neither_returns_empty()
    {
        var dialect = SqliteDialect.Instance;

        Assert.Equal(string.Empty, dialect.FormatLimit(null, null));
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_Int32_returns_INTEGER_Native()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.Int32");

        Assert.Equal("INTEGER", mapping.DbType);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_String_returns_TEXT_Native()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.String");

        Assert.Equal("TEXT", mapping.DbType);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_Guid_returns_TEXT_TextStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.Guid");

        Assert.Equal("TEXT", mapping.DbType);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_DateOnly_returns_TEXT_TextStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.DateOnly");

        Assert.Equal("TEXT", mapping.DbType);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_DateTimeOffset_returns_TEXT_TextStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.DateTimeOffset");

        Assert.Equal("TEXT", mapping.DbType);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_Boolean_returns_INTEGER_IntegerStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.Boolean");

        Assert.Equal("INTEGER", mapping.DbType);
        Assert.Equal(TypeStorageKind.IntegerStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_enum_returns_INTEGER_IntegerStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("MyApp.UserStatus", isEnum: true);

        Assert.Equal("INTEGER", mapping.DbType);
        Assert.Equal(TypeStorageKind.IntegerStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_unknown_type_returns_neutral_or_native()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("MyApp.SomeUnknownType");

        Assert.Equal(string.Empty, mapping.DbType);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }
}
