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
        Assert.Contains("var pId = cmd.CreateParameter();", output);
        Assert.Contains("pId.ParameterName = \"@id\";", output);
        Assert.Contains("pId.Value = id;", output);
        Assert.Contains("cmd.Parameters.Add(pId);", output);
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
        Assert.Contains("pEmail.Value = (object?)email ?? global::System.DBNull.Value;", output);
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
        Assert.Contains("pUser_Id.ParameterName = \"@id\";", output);
        Assert.Contains("pUser_Id.Value = user.Id;", output);
        Assert.Contains("pUser_Name.ParameterName = \"@name\";", output);
        Assert.Contains("pUser_Name.Value = user.Name;", output);
        Assert.Contains("pUser_Email.ParameterName = \"@email\";", output);
        Assert.Contains("pUser_Email.Value = (object?)user.Email ?? global::System.DBNull.Value;", output);
        Assert.Contains("cmd.Parameters.Add(pUser_Id);", output);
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
        Assert.Contains("pStatus.Value = (int)status;", output);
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

        Assert.Contains("pId.Value = id.ToString(\"D\");", writer.ToString());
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

        Assert.Contains("pD.Value = d.ToString(\"yyyy-MM-dd\", global::System.Globalization.CultureInfo.InvariantCulture);", writer.ToString());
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

        Assert.Contains("pT.Value = t.ToString(\"HH:mm:ss.fffffff\", global::System.Globalization.CultureInfo.InvariantCulture);", writer.ToString());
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

        Assert.Contains("pC.Value = c.ToString(\"O\", global::System.Globalization.CultureInfo.InvariantCulture);", writer.ToString());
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

        Assert.Contains("pFlag.Value = flag ? 1 : 0;", writer.ToString());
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
        Assert.Contains("pId.Value = id.HasValue ? (object)id.Value.ToString(\"D\") : global::System.DBNull.Value;", output);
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
        Assert.Contains("pStatus.Value = status.HasValue ? (object)(int)status.Value : global::System.DBNull.Value;", output);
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

        Assert.Contains("pName.Value = (object?)name ?? global::System.DBNull.Value;", writer.ToString());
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
        Assert.Contains("pUser_Id.Value = user.Id;", output);
        Assert.Contains("pUser_Status.Value = (int)user.Status;", output);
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

        Assert.Contains("pId.Value = id;", writer.ToString());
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
        var idx1 = output.IndexOf("pId.ParameterName", System.StringComparison.Ordinal);
        var idx2 = output.IndexOf("pName.ParameterName", System.StringComparison.Ordinal);
        Assert.True(idx1 >= 0 && idx2 >= 0);
        Assert.True(idx1 < idx2);
    }
}
