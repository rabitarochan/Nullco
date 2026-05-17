using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

public class EnumUnderlyingNarrowingTests
{
    private static EntityShapeModel EnumEntity(string memberType, string underlying)
        => new(
            "Sample.User",
            EntityConstructionMode.PositionalRecord,
            new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding(
                    ColumnName: "status",
                    MemberName: "Status",
                    MemberTypeFullName: memberType,
                    IsNullable: false,
                    ExplicitColumnName: null,
                    IsEnum: true,
                    EnumUnderlyingTypeFullName: underlying),
            }));

    [Theory]
    [InlineData("byte", "GetByte(o0)")]
    [InlineData("short", "GetInt16(o0)")]
    [InlineData("int", "GetInt32(o0)")]
    [InlineData("long", "GetInt64(o0)")]
    public void Sqlite_reader_for_enum_picks_correct_Get_for_signed_underlying(string underlying, string expectedFragment)
    {
        var writer = new IndentedWriter();
        var entity = EnumEntity("Sample.Status", underlying);

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        var output = writer.ToString();
        Assert.Contains("(global::Sample.Status)reader." + expectedFragment, output);
    }

    [Theory]
    [InlineData("ushort", "GetFieldValue<ushort>(o0)")]
    [InlineData("uint", "GetFieldValue<uint>(o0)")]
    [InlineData("ulong", "GetFieldValue<ulong>(o0)")]
    [InlineData("sbyte", "GetFieldValue<sbyte>(o0)")]
    public void Sqlite_reader_for_enum_uses_GetFieldValue_for_unsigned_or_sbyte_underlying(string underlying, string expectedFragment)
    {
        var writer = new IndentedWriter();
        var entity = EnumEntity("Sample.Flags", underlying);

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        var output = writer.ToString();
        Assert.Contains("(global::Sample.Flags)reader." + expectedFragment, output);
    }

    [Fact]
    public void Sqlite_reader_for_enum_with_null_underlying_falls_back_to_int()
    {
        // EnumUnderlyingTypeFullName が null (古い経路) でも、 既存挙動 (GetInt32) を維持する
        var writer = new IndentedWriter();
        var entity = EnumEntity("Sample.Status", underlying: null!);

        ReaderMappingEmitter.Emit(writer, entity, "reader", dialect: SqliteDialect.Instance);

        Assert.Contains("(global::Sample.Status)reader.GetInt32(o0)", writer.ToString());
    }

    [Theory]
    [InlineData("byte")]
    [InlineData("short")]
    [InlineData("int")]
    [InlineData("long")]
    [InlineData("ushort")]
    [InlineData("uint")]
    [InlineData("ulong")]
    public void ParameterBindingEmitter_casts_enum_value_to_correct_underlying(string underlying)
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel(
                Name: "status",
                TypeFullName: "Sample.Status",
                Kind: ParameterKind.Scalar,
                IsNullable: false,
                ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty,
                IsEnum: true,
                IsStructuralFragment: false,
                IsPageMagicArg: false,
                EnumUnderlyingTypeFullName: underlying),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        Assert.Contains(".Value = (" + underlying + ")status;", writer.ToString());
    }
}
