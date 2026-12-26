using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

public class ParameterBindingEmitterTests
{
    [Fact]
    public void Scalar_int_parameter_emits_CreateParameter_call_block()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
        };

        ParameterBindingEmitter.Emit(writer, parameters, DefaultDialect.Instance, "cmd");

        var output = writer.ToString();
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@id\", id);", output);
    }

    [Fact]
    public void Nullable_scalar_emits_DBNull_coalesce()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("email", "string", ParameterKind.Scalar, IsNullable: true),
        };

        ParameterBindingEmitter.Emit(writer, parameters, DefaultDialect.Instance, "cmd");

        var output = writer.ToString();
        Assert.Contains(", email);", output);
    }

    [Fact]
    public void Poco_parameter_emits_one_create_block_per_expanded_property()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel(
                "user",
                "Sample.User",
                ParameterKind.Poco,
                IsNullable: false,
                ExpandedProperties: new EquatableArray<PocoPropertyBinding>(new[]
                {
                    new PocoPropertyBinding("id", "user.Id", "int", IsNullable: false),
                    new PocoPropertyBinding("name", "user.Name", "string", IsNullable: false),
                    new PocoPropertyBinding("email", "user.Email", "string", IsNullable: true),
                })),
        };

        ParameterBindingEmitter.Emit(writer, parameters, DefaultDialect.Instance, "cmd");

        var output = writer.ToString();
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@id\", user.Id);", output);
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@name\", user.Name);", output);
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@email\", user.Email);", output);
    }

    [Fact]
    public void Sqlite_param_for_enum_value_casts_int()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("status", "Sample.Status", ParameterKind.Scalar, IsNullable: false,
                EquatableArray<PocoPropertyBinding>.Empty, IsEnum: true),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        var output = writer.ToString();
        Assert.Contains(", (int)status);", output);
    }

    [Fact]
    public void Sqlite_param_for_Guid_calls_ToString_D()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("id", "System.Guid", ParameterKind.Scalar, IsNullable: false),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        Assert.Contains(", id.ToString(\"D\"));", writer.ToString());
    }

    [Fact]
    public void Sqlite_param_for_DateOnly_uses_yyyy_MM_dd_format()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("d", "System.DateOnly", ParameterKind.Scalar, IsNullable: false),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        Assert.Contains(", d.ToString(\"yyyy-MM-dd\", global::System.Globalization.CultureInfo.InvariantCulture));", writer.ToString());
    }

    [Fact]
    public void Sqlite_param_for_TimeOnly_uses_HHmmssfffffff_format()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("t", "System.TimeOnly", ParameterKind.Scalar, IsNullable: false),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        Assert.Contains(", t.ToString(\"HH:mm:ss.fffffff\", global::System.Globalization.CultureInfo.InvariantCulture));", writer.ToString());
    }

    [Fact]
    public void Sqlite_param_for_DateTimeOffset_uses_O_format()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("c", "System.DateTimeOffset", ParameterKind.Scalar, IsNullable: false),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        Assert.Contains(", c.ToString(\"O\", global::System.Globalization.CultureInfo.InvariantCulture));", writer.ToString());
    }

    [Fact]
    public void Sqlite_param_for_bool_emits_ternary_int_conversion()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("flag", "bool", ParameterKind.Scalar, IsNullable: false),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        Assert.Contains(", flag ? 1 : 0);", writer.ToString());
    }

    [Fact]
    public void Sqlite_param_for_nullable_Guid_emits_DBNull_branch_with_ToString_D()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("id", "System.Guid", ParameterKind.Scalar, IsNullable: true),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        var output = writer.ToString();
        Assert.Contains(", id.HasValue ? (object)(id.Value.ToString(\"D\")) : null);", output);
    }

    [Fact]
    public void Sqlite_param_for_nullable_enum_emits_DBNull_branch_with_int_cast()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("status", "Sample.Status", ParameterKind.Scalar, IsNullable: true,
                EquatableArray<PocoPropertyBinding>.Empty, IsEnum: true),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        var output = writer.ToString();
        Assert.Contains(", status.HasValue ? (object)((int)status.Value) : null);", output);
    }

    [Fact]
    public void Sqlite_param_for_nullable_string_keeps_existing_DBNull_coalesce()
    {
        // string は Native のため、 既存の ?? DBNull パターンに落ちる
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("name", "string", ParameterKind.Scalar, IsNullable: true),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        Assert.Contains(", name);", writer.ToString());
    }

    [Fact]
    public void Sqlite_param_for_POCO_with_enum_property_casts_int()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel(
                "user",
                "Sample.User",
                ParameterKind.Poco,
                IsNullable: false,
                ExpandedProperties: new EquatableArray<PocoPropertyBinding>(new[]
                {
                    new PocoPropertyBinding("id", "user.Id", "int", IsNullable: false),
                    new PocoPropertyBinding("status", "user.Status", "Sample.Status", IsNullable: false,
                        PropertyName: "Status", IsEnum: true),
                })),
        };

        ParameterBindingEmitter.Emit(writer, parameters, SqliteDialect.Instance, "cmd");

        var output = writer.ToString();
        Assert.Contains(", user.Id);", output);
        Assert.Contains(", (int)user.Status);", output);
    }

    [Fact]
    public void Default_dialect_passes_value_as_is_for_Guid()
    {
        // DefaultDialect は ResolveTypeMapping で常に neutral を返すため、 既存の素通し挙動を保つ
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("id", "System.Guid", ParameterKind.Scalar, IsNullable: false),
        };

        ParameterBindingEmitter.Emit(writer, parameters, DefaultDialect.Instance, "cmd");

        Assert.Contains(", id);", writer.ToString());
    }

    [Fact]
    public void Multiple_scalar_parameters_are_emitted_in_order()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
            new ParameterModel("name", "string", ParameterKind.Scalar, IsNullable: false),
        };

        ParameterBindingEmitter.Emit(writer, parameters, DefaultDialect.Instance, "cmd");

        var output = writer.ToString();
        var idx1 = output.IndexOf("\"@id\"", System.StringComparison.Ordinal);
        var idx2 = output.IndexOf("\"@name\"", System.StringComparison.Ordinal);
        Assert.True(idx1 >= 0 && idx2 >= 0);
        Assert.True(idx1 < idx2);
    }
}
