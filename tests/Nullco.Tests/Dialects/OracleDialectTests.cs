using System.Data;
using Nullco.Dialects;

namespace Nullco.Tests.Dialects;

public class OracleDialectTests
{
    [Fact]
    public void Oracle_Instance_is_shared_singleton()
    {
        Assert.Same(OracleDialect.Instance, OracleDialect.Instance);
    }

    [Fact]
    public void Oracle_Instance_implements_IDialect()
    {
        IDialect dialect = OracleDialect.Instance;

        Assert.NotNull(dialect);
    }

    [Fact]
    public void Oracle_ParameterPrefix_is_colon()
    {
        // Oracle / ODP.NET 慣習の named placeholder ":name" を採用 (PostgreSql と同形式)。
        Assert.Equal(":", OracleDialect.Instance.ParameterPrefix);
    }

    [Fact]
    public void Oracle_QuoteIdentifier_wraps_in_double_quotes()
    {
        // Oracle は double-quote 識別子で大小文字を保持。 quote 無しなら大文字に正規化される。
        Assert.Equal("\"users\"", OracleDialect.Instance.QuoteIdentifier("users"));
        Assert.Equal("\"User Id\"", OracleDialect.Instance.QuoteIdentifier("User Id"));
    }

    [Fact]
    public void Oracle_FormatLimitClause_emits_OFFSET_FETCH_NEXT_concat_expression()
    {
        // Oracle 12c+ の OFFSET ... ROWS FETCH NEXT ... ROWS ONLY 構文 (SqlServer と同構造)。
        var expression = OracleDialect.Instance.FormatLimitClause("__limit", "__offset");

        Assert.Equal(
            "\"OFFSET \" + __offset + \" ROWS FETCH NEXT \" + __limit + \" ROWS ONLY\"",
            expression);
    }

    [Fact]
    public void Oracle_SubqueryAliasUsesAs_is_false()
    {
        // v3.4 hotfix-A: Oracle は subquery alias の前に AS keyword を許容しない (ORA-03048)。
        // 例: SELECT COUNT(*) FROM (...) AS __nullco_count_q は invalid、 AS を省略して
        //     SELECT COUNT(*) FROM (...) __nullco_count_q とする必要がある。
        // table alias は AS を許容するが、 subquery (derived table) alias は AS 不可。
        Assert.False(OracleDialect.Instance.SubqueryAliasUsesAs);
    }

    // ---------- ResolveTypeMapping: 数値 ----------

    [Theory]
    [InlineData("bool", DbType.Boolean, "NUMBER(1)")]
    [InlineData("System.Boolean", DbType.Boolean, "NUMBER(1)")]
    [InlineData("byte", DbType.Byte, "NUMBER(3)")]
    [InlineData("System.Byte", DbType.Byte, "NUMBER(3)")]
    [InlineData("short", DbType.Int16, "NUMBER(5)")]
    [InlineData("System.Int16", DbType.Int16, "NUMBER(5)")]
    [InlineData("int", DbType.Int32, "NUMBER(10)")]
    [InlineData("System.Int32", DbType.Int32, "NUMBER(10)")]
    [InlineData("long", DbType.Int64, "NUMBER(19)")]
    [InlineData("System.Int64", DbType.Int64, "NUMBER(19)")]
    [InlineData("float", DbType.Single, "BINARY_FLOAT")]
    [InlineData("System.Single", DbType.Single, "BINARY_FLOAT")]
    [InlineData("double", DbType.Double, "BINARY_DOUBLE")]
    [InlineData("System.Double", DbType.Double, "BINARY_DOUBLE")]
    [InlineData("decimal", DbType.Decimal, "NUMBER")]
    [InlineData("System.Decimal", DbType.Decimal, "NUMBER")]
    public void Oracle_ResolveTypeMapping_for_numeric_and_bool_types(string clr, DbType dbType, string native)
    {
        // Oracle は native boolean が 23c から、 それ以前は NUMBER(1) で代替 (CTO 軽微判断)。
        // 整数型は NUMBER(precision) で narrowing (byte=3, short=5, int=10, long=19)。
        var mapping = OracleDialect.Instance.ResolveTypeMapping(clr);

        Assert.Equal(dbType, mapping.DbType);
        Assert.Equal(native, mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: 文字列・char ----------

    [Fact]
    public void Oracle_ResolveTypeMapping_for_String_returns_VARCHAR2_4000_Native()
    {
        // Oracle の VARCHAR2 デフォルト最大長 4000 byte を採用。
        var mapping = OracleDialect.Instance.ResolveTypeMapping("System.String");

        Assert.Equal(DbType.String, mapping.DbType);
        Assert.Equal("VARCHAR2(4000)", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void Oracle_ResolveTypeMapping_for_Char_returns_CHAR1_TextStored()
    {
        // char は既存 Sqlite/SqlServer/PostgreSql と同じ TextStored 戦略を維持。
        var mapping = OracleDialect.Instance.ResolveTypeMapping("System.Char");

        Assert.Equal(DbType.StringFixedLength, mapping.DbType);
        Assert.Equal("CHAR(1)", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: 日時 ----------

    [Fact]
    public void Oracle_ResolveTypeMapping_for_DateTime_returns_TIMESTAMP_Native()
    {
        var mapping = OracleDialect.Instance.ResolveTypeMapping("System.DateTime");

        Assert.Equal(DbType.DateTime, mapping.DbType);
        Assert.Equal("TIMESTAMP", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void Oracle_ResolveTypeMapping_for_DateTimeOffset_returns_TIMESTAMP_WITH_TIME_ZONE_Native()
    {
        // Oracle は TIMESTAMP WITH TIME ZONE を Native 持ちできる (重要)。
        var mapping = OracleDialect.Instance.ResolveTypeMapping("System.DateTimeOffset");

        Assert.Equal(DbType.DateTimeOffset, mapping.DbType);
        Assert.Equal("TIMESTAMP WITH TIME ZONE", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void Oracle_ResolveTypeMapping_for_DateOnly_returns_DATE_TextStored()
    {
        // Oracle DATE は時刻部分も持つが、 既存 DateOnly = TextStored (ISO 8601 文字列) を維持して互換。
        var mapping = OracleDialect.Instance.ResolveTypeMapping("System.DateOnly");

        Assert.Equal(DbType.Date, mapping.DbType);
        Assert.Equal("DATE", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    [Fact]
    public void Oracle_ResolveTypeMapping_for_TimeOnly_returns_INTERVAL_DAY_TO_SECOND_TextStored()
    {
        // Oracle に純粋な TIME 型がないため INTERVAL DAY TO SECOND で代替、 TextStored は維持。
        var mapping = OracleDialect.Instance.ResolveTypeMapping("System.TimeOnly");

        Assert.Equal(DbType.Time, mapping.DbType);
        Assert.Equal("INTERVAL DAY TO SECOND", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.TextStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: GUID / binary ----------

    [Fact]
    public void Oracle_ResolveTypeMapping_for_Guid_returns_RAW16_BlobStored()
    {
        // ODP.NET は Guid 型の parameter 値を拒否するため、 byte[] にして渡す。
        var mapping = OracleDialect.Instance.ResolveTypeMapping("System.Guid");

        Assert.Equal(DbType.Binary, mapping.DbType);
        Assert.Equal("RAW(16)", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.BlobStored, mapping.StorageKind);
    }

    [Fact]
    public void Oracle_ResolveTypeMapping_for_ByteArray_returns_BLOB_BlobStored()
    {
        var mapping = OracleDialect.Instance.ResolveTypeMapping("System.Byte[]");

        Assert.Equal(DbType.Binary, mapping.DbType);
        Assert.Equal("BLOB", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.BlobStored, mapping.StorageKind);
    }

    [Fact]
    public void Oracle_ResolveTypeMapping_for_byte_array_keyword_returns_BLOB_BlobStored()
    {
        // 三角測量: keyword 表記 ("byte[]") も full name 表記 ("System.Byte[]") も同じ結果。
        var mapping = OracleDialect.Instance.ResolveTypeMapping("byte[]");

        Assert.Equal(DbType.Binary, mapping.DbType);
        Assert.Equal("BLOB", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.BlobStored, mapping.StorageKind);
    }

    // ---------- ResolveTypeMapping: enum / fall-back ----------

    [Fact]
    public void Oracle_ResolveTypeMapping_for_enum_defaults_to_NUMBER_10()
    {
        // enum は IntegerStored、 デフォルト underlying は int → DbType.Int32, NativeTypeName "NUMBER(10)"。
        var mapping = OracleDialect.Instance.ResolveTypeMapping("MyApp.UserStatus", isEnum: true);

        Assert.Equal(DbType.Int32, mapping.DbType);
        Assert.Equal("NUMBER(10)", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.IntegerStored, mapping.StorageKind);
    }

    [Fact]
    public void Oracle_ResolveTypeMapping_for_unknown_type_falls_back_to_Object()
    {
        var mapping = OracleDialect.Instance.ResolveTypeMapping("MyApp.SomeOpaqueType");

        Assert.Equal(DbType.Object, mapping.DbType);
        Assert.Equal(string.Empty, mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }
}
