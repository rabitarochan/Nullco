using System.Data;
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
    public void Sqlite_FormatLimitClause_emits_LIMIT_OFFSET_concat_expression()
    {
        // v3.1 N-7: FormatLimitClause は emit 時に渡される runtime 変数名から
        // SQL fragment を組み立てる C# 式文字列を返す。
        var dialect = SqliteDialect.Instance;

        var expression = dialect.FormatLimitClause("__limit", "__offset");

        Assert.Equal("\"LIMIT \" + __limit + \" OFFSET \" + __offset", expression);
    }

    [Fact]
    public void Sqlite_SubqueryAliasUsesAs_is_true()
    {
        // v3.4 hotfix-A: Sqlite は subquery alias の前に AS を許容 (ANSI 標準と同じ)。
        // 既存挙動 (... ) AS __nullco_count_q) を維持するため true を返す。
        Assert.True(SqliteDialect.Instance.SubqueryAliasUsesAs);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_Int32_returns_INTEGER_Native()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.Int32");

        Assert.Equal(DbType.Int64, mapping.DbType);
        Assert.Equal("INTEGER", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_String_returns_TEXT_Native()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.String");

        Assert.Equal(DbType.String, mapping.DbType);
        Assert.Equal("TEXT", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_Guid_returns_TEXT_TextStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.Guid");

        Assert.Equal(DbType.String, mapping.DbType);
        Assert.Equal("TEXT", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_DateOnly_returns_TEXT_TextStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.DateOnly");

        Assert.Equal(DbType.String, mapping.DbType);
        Assert.Equal("TEXT", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_DateTimeOffset_returns_TEXT_TextStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.DateTimeOffset");

        Assert.Equal(DbType.String, mapping.DbType);
        Assert.Equal("TEXT", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_Boolean_returns_INTEGER_IntegerStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("System.Boolean");

        Assert.Equal(DbType.Int64, mapping.DbType);
        Assert.Equal("INTEGER", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.IntegerStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_enum_returns_INTEGER_IntegerStored()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("MyApp.UserStatus", isEnum: true);

        Assert.Equal(DbType.Int64, mapping.DbType);
        Assert.Equal("INTEGER", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.IntegerStored, mapping.StorageKind);
    }

    [Fact]
    public void Sqlite_ResolveTypeMapping_for_unknown_type_returns_neutral_or_native()
    {
        var dialect = SqliteDialect.Instance;

        var mapping = dialect.ResolveTypeMapping("MyApp.SomeUnknownType");

        Assert.Equal(DbType.Object, mapping.DbType);
        Assert.Equal(string.Empty, mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }
}
