using System.Data;
using Nullco.Dialects;

namespace Nullco.Tests.Dialects;

public class PostgreSqlDialectTests
{
    [Fact]
    public void PostgreSql_Instance_is_shared_singleton()
    {
        Assert.Same(PostgreSqlDialect.Instance, PostgreSqlDialect.Instance);
    }

    [Fact]
    public void PostgreSql_Instance_implements_IDialect()
    {
        IDialect dialect = PostgreSqlDialect.Instance;

        Assert.NotNull(dialect);
    }

    [Fact]
    public void PostgreSql_ParameterPrefix_is_colon()
    {
        // PostgreSql/Npgsql で最も一般的な named placeholder 形式 ":name" を採用 (CTO 軽微判断)。
        // Npgsql は "@name" や "$1" も受理するが、 dialect として一貫した emit のため ":" を選択。
        Assert.Equal(":", PostgreSqlDialect.Instance.ParameterPrefix);
    }

    [Fact]
    public void PostgreSql_QuoteIdentifier_wraps_in_double_quotes()
    {
        // PostgreSql は標準 SQL の double-quote 識別子を採用。
        Assert.Equal("\"users\"", PostgreSqlDialect.Instance.QuoteIdentifier("users"));
        Assert.Equal("\"User Id\"", PostgreSqlDialect.Instance.QuoteIdentifier("User Id"));
    }

    [Fact]
    public void PostgreSql_FormatLimitClause_emits_LIMIT_OFFSET_concat_expression()
    {
        // PostgreSql は LIMIT/OFFSET の順序 (Sqlite と同形式)。
        var expression = PostgreSqlDialect.Instance.FormatLimitClause("__limit", "__offset");

        Assert.Equal(
            "\"LIMIT \" + __limit + \" OFFSET \" + __offset",
            expression);
    }

    [Fact]
    public void PostgreSql_SubqueryAliasUsesAs_is_true()
    {
        // v3.4 hotfix-A: PostgreSql は derived table alias の AS keyword を必須化している
        // (SELECT ... FROM (subquery) AS alias、 AS は省略不可)。 既存挙動を維持するため true。
        Assert.True(PostgreSqlDialect.Instance.SubqueryAliasUsesAs);
    }

    // ---------- ResolveTypeMapping: 数値 ----------

    [Theory]
    [InlineData("bool", DbType.Boolean, "boolean")]
    [InlineData("System.Boolean", DbType.Boolean, "boolean")]
    [InlineData("short", DbType.Int16, "smallint")]
    [InlineData("System.Int16", DbType.Int16, "smallint")]
    [InlineData("int", DbType.Int32, "integer")]
    [InlineData("System.Int32", DbType.Int32, "integer")]
    [InlineData("long", DbType.Int64, "bigint")]
    [InlineData("System.Int64", DbType.Int64, "bigint")]
    [InlineData("float", DbType.Single, "real")]
    [InlineData("System.Single", DbType.Single, "real")]
    [InlineData("double", DbType.Double, "double precision")]
    [InlineData("System.Double", DbType.Double, "double precision")]
    [InlineData("decimal", DbType.Decimal, "numeric")]
    [InlineData("System.Decimal", DbType.Decimal, "numeric")]
    public void PostgreSql_ResolveTypeMapping_for_numeric_types(string clr, DbType dbType, string native)
    {
        // 数値型は全て Native storage。
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping(clr);

        Assert.Equal(dbType, mapping.DbType);
        Assert.Equal(native, mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Theory]
    [InlineData("byte")]
    [InlineData("System.Byte")]
    public void PostgreSql_ResolveTypeMapping_for_Byte_maps_to_smallint_Native(string clr)
    {
        // PostgreSql には tinyint がないため smallint (int2) に格納する。
        // DbType は Int16 に narrowing する (Npgsql 慣習)。
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping(clr);

        Assert.Equal(DbType.Int16, mapping.DbType);
        Assert.Equal("smallint", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: 文字列・char ----------

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_String_returns_text_Native()
    {
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("System.String");

        Assert.Equal(DbType.String, mapping.DbType);
        Assert.Equal("text", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_Char_returns_char1_TextStored()
    {
        // char は既存 Sqlite/SqlServer と同じ TextStored 戦略を維持。
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("System.Char");

        Assert.Equal(DbType.StringFixedLength, mapping.DbType);
        Assert.Equal("char(1)", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: 日時 ----------

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_DateTime_returns_timestamp_Native()
    {
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("System.DateTime");

        Assert.Equal(DbType.DateTime, mapping.DbType);
        Assert.Equal("timestamp", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_DateTimeOffset_returns_timestamptz_Native()
    {
        // PostgreSql は timestamptz を Native 持ちできるのが Sqlite との大きな違い。
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("System.DateTimeOffset");

        Assert.Equal(DbType.DateTimeOffset, mapping.DbType);
        Assert.Equal("timestamptz", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_DateOnly_returns_date_TextStored()
    {
        // DateOnly は v2 H-8 で TextStored 経路を採用済。 PostgreSql も同じ TextStored で互換を維持。
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("System.DateOnly");

        Assert.Equal(DbType.Date, mapping.DbType);
        Assert.Equal("date", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_TimeOnly_returns_time_TextStored()
    {
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("System.TimeOnly");

        Assert.Equal(DbType.Time, mapping.DbType);
        Assert.Equal("time", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: GUID / binary ----------

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_Guid_returns_uuid_Native()
    {
        // PostgreSql は Guid を uuid として Native 持ちできる (Sqlite と違う重要点)。
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("System.Guid");

        Assert.Equal(DbType.Guid, mapping.DbType);
        Assert.Equal("uuid", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_ByteArray_returns_bytea_BlobStored()
    {
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("System.Byte[]");

        Assert.Equal(DbType.Binary, mapping.DbType);
        Assert.Equal("bytea", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.BlobStored, mapping.StorageKind);
    }

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_byte_array_keyword_returns_bytea_BlobStored()
    {
        // 三角測量: keyword 表記 ("byte[]") も full name 表記 ("System.Byte[]") も同じ結果。
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("byte[]");

        Assert.Equal(DbType.Binary, mapping.DbType);
        Assert.Equal("bytea", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.BlobStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: enum / fall-back ----------

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_enum_defaults_to_integer()
    {
        // enum は IntegerStored、 デフォルト underlying は int → DbType.Int32, NativeTypeName "integer"。
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("MyApp.UserStatus", isEnum: true);

        Assert.Equal(DbType.Int32, mapping.DbType);
        Assert.Equal("integer", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.IntegerStored, mapping.StorageKind);
    }

    [Fact]
    public void PostgreSql_ResolveTypeMapping_for_unknown_type_falls_back_to_Object()
    {
        var mapping = PostgreSqlDialect.Instance.ResolveTypeMapping("MyApp.SomeOpaqueType");

        Assert.Equal(DbType.Object, mapping.DbType);
        Assert.Equal(string.Empty, mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }
}
