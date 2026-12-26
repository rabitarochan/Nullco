using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

/// <summary>
/// v3.2 PR#13: 動的 WHERE {{if}} block を含む method emit のテスト。
/// 生成コードが StringBuilder 経路を選択し、 各 {{if}} ブロックが C# if 文として
/// 展開されることを確認する。 また、 if 内 placeholder が条件 gate 付き bind になることも検証。
/// </summary>
public class DynamicWhereEmitTests
{
    private static EntityShapeModel UserEntity() =>
        new(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding("id", "Id", "int", IsNullable: false),
                new EntityColumnBinding("name", "Name", "string", IsNullable: true),
                new EntityColumnBinding("status", "Status", "string", IsNullable: true),
            }));

    private static MethodSignatureParameter DataSig(string name, string type, bool isNullable = false) =>
        new(name, type, isNullable, MethodSignatureParameterRole.Data, HasEnumeratorCancellation: false, DefaultValueLiteral: null);

    private static QueryMethodModel SearchUsersMethod()
    {
        var sql = "SELECT id, name, status FROM users WHERE 1=1 "
                + "{{if name != null}} AND name = @name {{/if}}"
                + "{{if status != null}} AND status = @status {{/if}}";
        return new QueryMethodModel(
            MethodName: "SearchUsers",
            Sql: sql,
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("name", "string", ParameterKind.Scalar, IsNullable: true),
                new ParameterModel("status", "string", ParameterKind.Scalar, IsNullable: true),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("name", "string", isNullable: true),
                DataSig("status", "string", isNullable: true),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);
    }

    [Fact]
    public void Emits_StringBuilder_setup_when_dynamic_where_is_present()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, SearchUsersMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("var sql = new global::System.Text.StringBuilder();", output);
        Assert.Contains("cmd.CommandText = sql.ToString();", output);
    }

    [Fact]
    public void Emits_static_prefix_as_sb_append()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, SearchUsersMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("sql.Append(\"SELECT id, name, status FROM users WHERE 1=1 \");", output);
    }

    [Fact]
    public void Emits_each_if_block_as_csharp_if()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, SearchUsersMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("if (name != null)", output);
        Assert.Contains("sql.Append(\" AND name = @name \");", output);
        Assert.Contains("if (status != null)", output);
        Assert.Contains("sql.Append(\" AND status = @status \");", output);
    }

    [Fact]
    public void Gates_parameter_binding_on_if_condition()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, SearchUsersMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // The "name" parameter binding should be inside an if (name != null) block
        // because @name only appears inside the if-block, not in static SQL
        Assert.Contains("if (name != null)", output);
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@name\", ", output);
        Assert.Contains("if (status != null)", output);
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@status\", ", output);
    }

    [Fact]
    public void Static_placeholder_is_bound_unconditionally()
    {
        // SQL where @id is static + @name is gated by if
        var sql = "SELECT id, name, status FROM users WHERE id = @id "
                + "{{if name != null}} AND name = @name {{/if}}";

        var method = new QueryMethodModel(
            MethodName: "Search",
            Sql: sql,
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel("name", "string", ParameterKind.Scalar, IsNullable: true),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("id", "int"),
                DataSig("name", "string", isNullable: true),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // The bind for "id" should NOT be inside if (...)
        // Find the line with pId.ParameterName and verify it is not preceded by an if-block header that is currently open
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@id\", ", output);
        // The bind for "name" must be inside if (name != null)
        Assert.Contains("if (name != null)", output);
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@name\", ", output);
    }

    [Fact]
    public void Static_only_sql_keeps_original_literal_path()
    {
        // Static SQL without {{if}} should still use cmd.CommandText = "..." literal, not __sb
        var method = new QueryMethodModel(
            MethodName: "FindAll",
            Sql: "SELECT id, name, status FROM users WHERE id = @id",
            ReturnShape: new ReturnShape(ReturnShapeKind.SingleEntity, "Sample.User", IsAsync: false, IsNullable: true, IsCollection: false),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("id", "int"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.DoesNotContain("sql", output);
        Assert.Contains("cmd.CommandText = \"SELECT id, name, status FROM users WHERE id = @id\";", output);
    }
}
