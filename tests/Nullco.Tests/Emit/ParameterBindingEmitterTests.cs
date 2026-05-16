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
    public void CancellationToken_and_Transaction_kinds_are_skipped()
    {
        var writer = new IndentedWriter();
        var parameters = new[]
        {
            new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
            new ParameterModel("ct", "System.Threading.CancellationToken", ParameterKind.CancellationToken, IsNullable: false),
            new ParameterModel("tx", "System.Data.Common.DbTransaction", ParameterKind.Transaction, IsNullable: true),
        };

        ParameterBindingEmitter.Emit(writer, parameters, DefaultDialect.Instance, "cmd");

        var output = writer.ToString();
        Assert.Contains("pId", output);
        Assert.DoesNotContain("pCt", output);
        Assert.DoesNotContain("pTx", output);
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
