using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

public class MethodEmitterTests
{
    private static EntityShapeModel UserEntity() =>
        new(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding("id", "Id", "int", IsNullable: false),
                new EntityColumnBinding("name", "Name", "string", IsNullable: false),
                new EntityColumnBinding("email", "Email", "string", IsNullable: true),
            }));

    private static QueryMethodModel SyncSingleEntityMethod() =>
        new(
            MethodName: "FindById",
            Sql: "SELECT id, name, email FROM users WHERE id = @id",
            ReturnShape: new ReturnShape(ReturnShapeKind.SingleEntity, "Sample.User", IsAsync: false, IsNullable: true, IsCollection: false),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel AsyncSingleEntityMethod() =>
        new(
            MethodName: "FindByIdAsync",
            Sql: "SELECT id, name, email FROM users WHERE id = @id",
            ReturnShape: new ReturnShape(ReturnShapeKind.SingleEntity, "Sample.User", IsAsync: true, IsNullable: true, IsCollection: false),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel("ct", "System.Threading.CancellationToken", ParameterKind.CancellationToken, IsNullable: false),
            }),
            CancellationTokenParamName: "ct",
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Sync_SingleEntity_emits_partial_method_with_proper_signature()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, SyncSingleEntityMethod(), DefaultDialect.Instance, connectionMemberName: "_connection");

        var output = writer.ToString();
        Assert.Contains("public partial global::Sample.User? FindById(int id)", output);
        Assert.Contains("using var cmd = _connection.CreateCommand();", output);
        Assert.Contains("cmd.CommandText = \"SELECT id, name, email FROM users WHERE id = @id\";", output);
        Assert.Contains("pId.ParameterName = \"@id\";", output);
        Assert.Contains("if (_connection.State != global::System.Data.ConnectionState.Open)", output);
        Assert.Contains("_connection.Open();", output);
        Assert.Contains("using var reader = cmd.ExecuteReader(global::System.Data.CommandBehavior.SingleRow);", output);
        Assert.Contains("if (!reader.Read()) return null;", output);
        Assert.Contains("int o0 = reader.GetOrdinal(\"id\")", output);
        Assert.Contains("o1 = reader.GetOrdinal(\"name\")", output);
        Assert.Contains("o2 = reader.GetOrdinal(\"email\")", output);
        Assert.Contains("return new global::Sample.User(", output);
        Assert.DoesNotContain("await", output);
    }

    [Fact]
    public void Async_SingleEntity_emits_async_signature_with_CancellationToken_propagation()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, AsyncSingleEntityMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("public async partial global::System.Threading.Tasks.Task<global::Sample.User?> FindByIdAsync(int id, global::System.Threading.CancellationToken ct)", output);
        Assert.Contains("await using var cmd = _connection.CreateCommand();", output);
        Assert.Contains("await _connection.OpenAsync(ct).ConfigureAwait(false);", output);
        Assert.Contains("await using var reader = await cmd.ExecuteReaderAsync(global::System.Data.CommandBehavior.SingleRow, ct).ConfigureAwait(false);", output);
        Assert.Contains("if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;", output);
        Assert.Contains("return new global::Sample.User(", output);
    }

    [Fact]
    public void Async_without_CancellationToken_uses_default_token()
    {
        var writer = new IndentedWriter();
        var method = AsyncSingleEntityMethod() with
        {
            CancellationTokenParamName = null,
            Parameters = new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
            }),
        };

        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("default(global::System.Threading.CancellationToken)", output);
        Assert.Contains("public async partial global::System.Threading.Tasks.Task<global::Sample.User?> FindByIdAsync(int id)", output);
    }

    [Fact]
    public void Unsupported_return_shape_emits_nothing()
    {
        var writer = new IndentedWriter();
        var method = SyncSingleEntityMethod() with
        {
            ReturnShape = new ReturnShape(ReturnShapeKind.Scalar, "int", IsAsync: false, IsNullable: false, IsCollection: false),
            Entity = null,
        };

        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        Assert.Equal(string.Empty, writer.ToString());
    }
}
