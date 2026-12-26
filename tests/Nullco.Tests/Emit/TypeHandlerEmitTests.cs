using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Tests.Emit;

public class TypeHandlerEmitTests
{
    private static NullcoBuildOptions OptionsWithHandler(string handlerType, string targetType)
    {
        var handlers = new EquatableArray<TypeHandlerInfo>(
            new[] { new TypeHandlerInfo(handlerType, targetType) });
        return new NullcoBuildOptions(null, null, ConfigureAwait: false, TypeHandlers: handlers);
    }

    [Fact]
    public void ReaderMappingEmitter_uses_handler_Get_when_target_type_matches()
    {
        var writer = new IndentedWriter();
        var entity = new EntityShapeModel(
            "Sample.User",
            EntityConstructionMode.PositionalRecord,
            new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding("id", "Id", "int", IsNullable: false),
                new EntityColumnBinding("token", "Token", "NodaTime.Instant", IsNullable: false),
            }));
        var options = OptionsWithHandler("MyApp.NodaInstantHandler", "NodaTime.Instant");

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance, options: options);

        var output = writer.ToString();
        Assert.Contains("__nullcoHandler_NodaTime_Instant.Get(reader, tokenColumn)", output);
        // 既存 4-storage fallback も維持: int は普通の GetInt32
        Assert.Contains("reader.GetInt32(idColumn)", output);
    }

    [Fact]
    public void ReaderMappingEmitter_handles_nullable_target_via_IsDBNull_then_handler_Get()
    {
        var writer = new IndentedWriter();
        var entity = new EntityShapeModel(
            "Sample.User",
            EntityConstructionMode.PositionalRecord,
            new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding("token", "Token", "NodaTime.Instant", IsNullable: true),
            }));
        var options = OptionsWithHandler("MyApp.NodaInstantHandler", "NodaTime.Instant");

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance, options: options);

        var output = writer.ToString();
        Assert.Contains("reader.IsDBNull(tokenColumn)", output);
        Assert.Contains("__nullcoHandler_NodaTime_Instant.Get(reader, tokenColumn)", output);
    }

    [Fact]
    public void ReaderMappingEmitter_does_not_use_handler_when_target_type_does_not_match()
    {
        // ハンドラなし: 既存 4-storage 経路を使うこと
        var writer = new IndentedWriter();
        var entity = new EntityShapeModel(
            "Sample.X",
            EntityConstructionMode.PositionalRecord,
            new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding("g", "G", "System.Guid", IsNullable: false),
            }));
        var options = OptionsWithHandler("MyApp.NodaInstantHandler", "NodaTime.Instant");

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance, options: options);

        // ハンドラ未提供型 (Guid) は既存 TextStored 経路 (Guid.Parse(GetString))
        Assert.Contains("global::System.Guid.Parse(reader.GetString(gColumn))", writer.ToString());
        Assert.DoesNotContain("__nullcoHandler_System_Guid", writer.ToString());
    }

    [Fact]
    public void ParameterBindingEmitter_uses_handler_Set_when_target_type_matches()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel(
                Name: "token",
                TypeFullName: "NodaTime.Instant",
                Kind: ParameterKind.Scalar,
                IsNullable: false,
                ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty,
                IsEnum: false),
        };
        var options = OptionsWithHandler("MyApp.NodaInstantHandler", "NodaTime.Instant");

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd", options);

        var output = writer.ToString();
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@token\", token, __nullcoHandler_NodaTime_Instant);", output);
    }

    [Fact]
    public void ParameterBindingEmitter_unchanged_when_no_handler_matches()
    {
        // ハンドラ無し型 (string): 既存 Native 経路
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel(
                Name: "name",
                TypeFullName: "string",
                Kind: ParameterKind.Scalar,
                IsNullable: false,
                ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty,
                IsEnum: false),
        };
        var options = OptionsWithHandler("MyApp.NodaInstantHandler", "NodaTime.Instant");

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd", options);

        var output = writer.ToString();
        Assert.DoesNotContain("__nullcoHandler_NodaTime_Instant", output);
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@name\", name);", output);
    }
}
