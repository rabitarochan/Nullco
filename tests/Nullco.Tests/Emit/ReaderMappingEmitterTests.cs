using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

public class ReaderMappingEmitterTests
{
    private static EntityShapeModel Entity(string typeName, EntityConstructionMode mode, params EntityColumnBinding[] cols) =>
        new(typeName, mode, new EquatableArray<EntityColumnBinding>(cols));

    private static EntityColumnBinding Col(string column, string member, string type, bool nullable = false) =>
        new(column, member, type, nullable);

    [Fact]
    public void Positional_record_emits_ctor_call_with_ordinal_variables()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.User", EntityConstructionMode.PositionalRecord,
            Col("id", "Id", "int"),
            Col("name", "Name", "string"));

        ReaderMappingEmitter.Emit(writer, entity, readerVarName: "reader");

        var output = writer.ToString();
        Assert.Contains("new global::Sample.User(", output);
        Assert.Contains("reader.GetInt32(idColumn)", output);
        Assert.Contains("reader.GetString(nameColumn)", output);
    }

    [Fact]
    public void Nullable_string_column_emits_IsDBNull_check()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.User", EntityConstructionMode.PositionalRecord,
            Col("id", "Id", "int"),
            Col("email", "Email", "string", nullable: true));

        ReaderMappingEmitter.Emit(writer, entity, "reader");

        var output = writer.ToString();
        Assert.Contains("reader.IsDBNull(emailColumn) ? null : reader.GetString(emailColumn)", output);
    }

    [Fact]
    public void Init_properties_emits_object_initializer()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.User", EntityConstructionMode.InitProperties,
            Col("id", "Id", "int"),
            Col("name", "Name", "string"));

        ReaderMappingEmitter.Emit(writer, entity, "reader");

        var output = writer.ToString();
        Assert.Contains("new global::Sample.User", output);
        Assert.Contains("{", output);
        Assert.Contains("Id = reader.GetInt32(idColumn)", output);
        Assert.Contains("Name = reader.GetString(nameColumn)", output);
        Assert.Contains("}", output);
    }

    [Fact]
    public void Ctor_and_props_emits_ctor_args_then_object_initializer_for_extras()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.User", EntityConstructionMode.CtorAndProps,
            Col("id", "Id", "int"),
            Col("name", "Name", "string"),
            Col("email", "Email", "string", nullable: true));

        ReaderMappingEmitter.Emit(writer, entity, "reader",
            ctorArgCount: 2);

        var output = writer.ToString();
        Assert.Contains("new global::Sample.User(reader.GetInt32(idColumn), reader.GetString(nameColumn))", GeneratedText.SingleLine(output));
        Assert.Contains("Email = reader.IsDBNull(emailColumn) ? null : reader.GetString(emailColumn)", output);
    }

    [Fact]
    public void Collection_loop_emits_while_Read_and_Add_for_positional_record()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.User", EntityConstructionMode.PositionalRecord,
            Col("id", "Id", "int"),
            Col("name", "Name", "string"));

        ReaderMappingEmitter.EmitCollectionLoop(writer, entity, readerVar: "reader", resultListVar: "__result", isAsync: false, ctVar: null);

        var output = writer.ToString();
        Assert.Contains("while (reader.Read())", output);
        Assert.Contains("__result.Add(new global::Sample.User(reader.GetInt32(idColumn), reader.GetString(nameColumn)))", GeneratedText.SingleLine(output));
    }

    [Fact]
    public void Async_collection_loop_uses_ReadAsync_with_token()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.User", EntityConstructionMode.PositionalRecord,
            Col("id", "Id", "int"));

        ReaderMappingEmitter.EmitCollectionLoop(writer, entity, "reader", "__result", isAsync: true, ctVar: "ct");

        var output = writer.ToString();
        Assert.Contains("while (await reader.ReadAsync(ct).ConfigureAwait(false))", output);
        Assert.Contains("__result.Add(new global::Sample.User(reader.GetInt32(idColumn)))", GeneratedText.SingleLine(output));
    }

    [Theory]
    [InlineData("int", "GetInt32")]
    [InlineData("long", "GetInt64")]
    [InlineData("short", "GetInt16")]
    [InlineData("byte", "GetByte")]
    [InlineData("bool", "GetBoolean")]
    [InlineData("string", "GetString")]
    [InlineData("decimal", "GetDecimal")]
    [InlineData("double", "GetDouble")]
    [InlineData("float", "GetFloat")]
    [InlineData("System.DateTime", "GetDateTime")]
    [InlineData("System.Guid", "GetGuid")]
    public void Reader_method_is_selected_per_primitive_type(string typeFullName, string expectedMethod)
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("v", "V", typeFullName));

        ReaderMappingEmitter.Emit(writer, entity, "reader");

        Assert.Contains(expectedMethod + "(vColumn)", writer.ToString());
    }

    [Fact]
    public void Sqlite_reader_for_enum_property_casts_int32()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.User", EntityConstructionMode.PositionalRecord,
            new EntityColumnBinding("status", "Status", "Sample.Status", IsNullable: false, IsEnum: true));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        Assert.Contains("(global::Sample.Status)reader.GetInt32(statusColumn)", writer.ToString());
    }

    [Fact]
    public void Sqlite_reader_for_Guid_property_uses_GuidParse_GetString()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("g", "G", "System.Guid"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        Assert.Contains("global::System.Guid.Parse(reader.GetString(gColumn))", writer.ToString());
    }

    [Fact]
    public void Sqlite_reader_for_DateOnly_uses_ParseExact_yyyy_MM_dd()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("d", "D", "System.DateOnly"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        var output = writer.ToString();
        Assert.Contains("global::System.DateOnly.ParseExact(reader.GetString(dColumn), \"yyyy-MM-dd\", global::System.Globalization.CultureInfo.InvariantCulture)", output);
    }

    [Fact]
    public void Sqlite_reader_for_TimeOnly_accepts_any_number_of_fraction_digits()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("t", "T", "System.TimeOnly"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        var output = writer.ToString();
        Assert.Contains("global::System.TimeOnly.Parse(reader.GetString(tColumn), global::System.Globalization.CultureInfo.InvariantCulture)", output);
    }

    [Fact]
    public void Sqlite_reader_for_DateTimeOffset_uses_Parse_with_RoundtripKind()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("c", "C", "System.DateTimeOffset"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        var output = writer.ToString();
        Assert.Contains("global::System.DateTimeOffset.Parse(reader.GetString(cColumn), global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind)", output);
    }

    [Fact]
    public void Sqlite_reader_for_bool_uses_GetInt32_compare()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("f", "F", "bool"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        Assert.Contains("reader.GetInt32(fColumn) != 0", writer.ToString());
    }

    [Fact]
    public void Sqlite_reader_for_DateTime_uses_Parse_with_RoundtripKind()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("c", "C", "System.DateTime"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        Assert.Contains("global::System.DateTime.Parse(reader.GetString(cColumn), global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind)", writer.ToString());
    }

    [Fact]
    public void Sqlite_reader_for_decimal_uses_decimal_Parse_invariant()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("p", "P", "decimal"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        Assert.Contains("decimal.Parse(reader.GetString(pColumn), global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture)", writer.ToString());
    }

    [Fact]
    public void Sqlite_reader_for_nullable_Guid_emits_IsDBNull_check_with_TextStored_path()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            new EntityColumnBinding("g", "G", "System.Guid", IsNullable: true));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        var output = writer.ToString();
        Assert.Contains("reader.IsDBNull(gColumn)", output);
        Assert.Contains("global::System.Guid.Parse(reader.GetString(gColumn))", output);
    }

    [Fact]
    public void Default_dialect_falls_back_to_existing_ReaderMethodMap_for_Guid()
    {
        // DefaultDialect は ResolveTypeMapping で常に neutral (Native, DbType="") を返す。
        // ReaderMappingEmitter は dialect 経由で StorageKind を引けないため、
        // 既存の ReaderMethodMap (GetGuid) にフォールバックすること。
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("g", "G", "System.Guid"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: DefaultDialect.Instance);

        Assert.Contains("reader.GetGuid(gColumn)", writer.ToString());
    }

    [Fact]
    public void Default_dialect_falls_back_to_existing_ReaderMethodMap_for_bool()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("f", "F", "bool"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: DefaultDialect.Instance);

        Assert.Contains("reader.GetBoolean(fColumn)", writer.ToString());
    }

    [Fact]
    public void Reader_without_dialect_still_works_via_existing_overload()
    {
        // 後方互換: dialect を指定しなかった場合も既存の挙動を保つ
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("id", "Id", "int"));

        ReaderMappingEmitter.Emit(writer, entity, "reader");

        Assert.Contains("reader.GetInt32(idColumn)", writer.ToString());
    }

    // ---------- v3.4 PR#23 Bug 1 (N-9): char TextStored は __NullcoCharFromText 経由で空文字 safe にする ----------

    [Fact]
    public void Sqlite_reader_for_char_uses_NullcoCharFromText_helper_not_direct_index()
    {
        // DB 側が "" を返した時に [0] でアクセスすると IndexOutOfRangeException になるため、
        // helper method __NullcoCharFromText 経由で空文字 → '\0' とする
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            Col("c", "C", "char"));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        var output = writer.ToString();
        Assert.Contains("__NullcoCharFromText(reader.GetString(cColumn))", output);
        Assert.DoesNotContain("reader.GetString(cColumn)[0]", output);
    }

    [Fact]
    public void Sqlite_reader_for_nullable_char_still_emits_IsDBNull_then_NullcoCharFromText()
    {
        var writer = new IndentedWriter();
        var entity = Entity("Sample.X", EntityConstructionMode.PositionalRecord,
            new EntityColumnBinding("c", "C", "char", IsNullable: true));

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        var output = writer.ToString();
        Assert.Contains("reader.IsDBNull(cColumn)", output);
        Assert.Contains("__NullcoCharFromText(reader.GetString(cColumn))", output);
        Assert.DoesNotContain("reader.GetString(cColumn)[0]", output);
    }
}
