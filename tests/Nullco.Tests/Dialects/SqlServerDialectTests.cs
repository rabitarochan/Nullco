using System.Data;
using Nullco.Dialects;

namespace Nullco.Tests.Dialects;

public class SqlServerDialectTests
{
    [Fact]
    public void SqlServer_Instance_is_shared_singleton()
    {
        Assert.Same(SqlServerDialect.Instance, SqlServerDialect.Instance);
    }

    [Fact]
    public void SqlServer_Instance_implements_IDialect()
    {
        IDialect dialect = SqlServerDialect.Instance;

        Assert.NotNull(dialect);
    }

    [Fact]
    public void SqlServer_ParameterPrefix_is_at_sign()
    {
        Assert.Equal("@", SqlServerDialect.Instance.ParameterPrefix);
    }

    [Fact]
    public void SqlServer_QuoteIdentifier_wraps_in_brackets()
    {
        Assert.Equal("[users]", SqlServerDialect.Instance.QuoteIdentifier("users"));
        Assert.Equal("[User Id]", SqlServerDialect.Instance.QuoteIdentifier("User Id"));
    }

    [Fact]
    public void SqlServer_FormatLimitClause_emits_OFFSET_FETCH_NEXT_concat_expression()
    {
        // SQL Server 2012+: OFFSET {n} ROWS FETCH NEXT {n} ROWS ONLY (ORDER BY 必須)。
        var expression = SqlServerDialect.Instance.FormatLimitClause("__limit", "__offset");

        Assert.Equal(
            "\"OFFSET \" + __offset + \" ROWS FETCH NEXT \" + __limit + \" ROWS ONLY\"",
            expression);
    }

    [Fact]
    public void SqlServer_SubqueryAliasUsesAs_is_true()
    {
        // v3.4 hotfix-A: SqlServer は derived table alias の AS keyword を許容 (ANSI 標準と同じ)。
        // 既存挙動 (... ) AS __nullco_count_q) を維持するため true を返す。
        Assert.True(SqlServerDialect.Instance.SubqueryAliasUsesAs);
    }

    // ---------- ResolveTypeMapping: 数値 ----------

    [Theory]
    [InlineData("bool", DbType.Boolean, "bit")]
    [InlineData("System.Boolean", DbType.Boolean, "bit")]
    [InlineData("byte", DbType.Byte, "tinyint")]
    [InlineData("System.Byte", DbType.Byte, "tinyint")]
    [InlineData("short", DbType.Int16, "smallint")]
    [InlineData("System.Int16", DbType.Int16, "smallint")]
    [InlineData("int", DbType.Int32, "int")]
    [InlineData("System.Int32", DbType.Int32, "int")]
    [InlineData("long", DbType.Int64, "bigint")]
    [InlineData("System.Int64", DbType.Int64, "bigint")]
    [InlineData("float", DbType.Single, "real")]
    [InlineData("System.Single", DbType.Single, "real")]
    [InlineData("double", DbType.Double, "float")]
    [InlineData("System.Double", DbType.Double, "float")]
    [InlineData("decimal", DbType.Decimal, "decimal")]
    [InlineData("System.Decimal", DbType.Decimal, "decimal")]
    public void SqlServer_ResolveTypeMapping_for_numeric_types(string clr, DbType dbType, string native)
    {
        // 数値型は全て Native storage。
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping(clr);

        Assert.Equal(dbType, mapping.DbType);
        Assert.Equal(native, mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: 文字列・char ----------

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_String_returns_nvarchar_Native()
    {
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("System.String");

        Assert.Equal(DbType.String, mapping.DbType);
        Assert.Equal("nvarchar", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_Char_returns_nchar1_TextStored()
    {
        // char は既存 (Sqlite) と同じ TextStored 戦略を維持。
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("System.Char");

        Assert.Equal(DbType.StringFixedLength, mapping.DbType);
        Assert.Equal("nchar(1)", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: 日時 ----------

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_DateTime_returns_datetime2_Native()
    {
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("System.DateTime");

        Assert.Equal(DbType.DateTime2, mapping.DbType);
        Assert.Equal("datetime2", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_DateTimeOffset_returns_datetimeoffset_Native()
    {
        // SqlServer は datetimeoffset を Native 持ちできるのが Sqlite との大きな違い。
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("System.DateTimeOffset");

        Assert.Equal(DbType.DateTimeOffset, mapping.DbType);
        Assert.Equal("datetimeoffset", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_DateOnly_returns_date_TextStored()
    {
        // DateOnly は v2 H-8 で TextStored 経路を採用済。 SqlServer も同じ TextStored で互換を維持。
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("System.DateOnly");

        Assert.Equal(DbType.Date, mapping.DbType);
        Assert.Equal("date", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_TimeOnly_returns_time_TextStored()
    {
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("System.TimeOnly");

        Assert.Equal(DbType.Time, mapping.DbType);
        Assert.Equal("time", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: GUID / binary ----------

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_Guid_returns_uniqueidentifier_Native()
    {
        // SqlServer は Guid を uniqueidentifier として Native 持ちできる (Sqlite と違う重要点)。
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("System.Guid");

        Assert.Equal(DbType.Guid, mapping.DbType);
        Assert.Equal("uniqueidentifier", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_ByteArray_returns_varbinary_BlobStored()
    {
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("System.Byte[]");

        Assert.Equal(DbType.Binary, mapping.DbType);
        Assert.Equal("varbinary(max)", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.BlobStored, mapping.StorageKind);
    }

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_byte_array_keyword_returns_varbinary_BlobStored()
    {
        // 三角測量: keyword 表記 ("byte[]") も full name 表記 ("System.Byte[]") も同じ結果。
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("byte[]");

        Assert.Equal(DbType.Binary, mapping.DbType);
        Assert.Equal("varbinary(max)", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.BlobStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: enum / fall-back ----------

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_enum_defaults_to_int()
    {
        // enum は IntegerStored、 デフォルト underlying は int → DbType.Int32, NativeTypeName "int"。
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("MyApp.UserStatus", isEnum: true);

        Assert.Equal(DbType.Int32, mapping.DbType);
        Assert.Equal("int", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.IntegerStored, mapping.StorageKind);
    }

    [Fact]
    public void SqlServer_ResolveTypeMapping_for_unknown_type_falls_back_to_Object()
    {
        var mapping = SqlServerDialect.Instance.ResolveTypeMapping("MyApp.SomeOpaqueType");

        Assert.Equal(DbType.Object, mapping.DbType);
        Assert.Equal(string.Empty, mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }
}
