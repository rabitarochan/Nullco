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
        Assert.Contains("reader.GetInt32(o0)", output);
        Assert.Contains("reader.GetString(o1)", output);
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
        Assert.Contains("reader.IsDBNull(o1) ? null : reader.GetString(o1)", output);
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
        Assert.Contains("Id = reader.GetInt32(o0)", output);
        Assert.Contains("Name = reader.GetString(o1)", output);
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
        Assert.Contains("new global::Sample.User(reader.GetInt32(o0), reader.GetString(o1))", output);
        Assert.Contains("Email = reader.IsDBNull(o2) ? null : reader.GetString(o2)", output);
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
        Assert.Contains("__result.Add(new global::Sample.User(reader.GetInt32(o0), reader.GetString(o1)))", output);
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
        Assert.Contains("__result.Add(new global::Sample.User(reader.GetInt32(o0)))", output);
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

        Assert.Contains(expectedMethod + "(o0)", writer.ToString());
    }
}
