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

    private static MethodSignatureParameter DataSig(string name, string type, bool isNullable = false) =>
        new(name, type, isNullable, MethodSignatureParameterRole.Data, HasEnumeratorCancellation: false, DefaultValueLiteral: null);

    private static MethodSignatureParameter CtSig(string name, bool hasEnumeratorCancellation = false) =>
        new(name, "System.Threading.CancellationToken", IsNullable: false, MethodSignatureParameterRole.CancellationToken, HasEnumeratorCancellation: hasEnumeratorCancellation, DefaultValueLiteral: null);

    private static MethodSignatureParameter TxSig(string name) =>
        new(name, "System.Data.Common.DbTransaction", IsNullable: true, MethodSignatureParameterRole.Transaction, HasEnumeratorCancellation: false, DefaultValueLiteral: null);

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
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("id", "int"),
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
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("id", "int"),
                CtSig("ct"),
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
            SignatureParameters = new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("id", "int"),
            }),
        };

        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("default(global::System.Threading.CancellationToken)", output);
        Assert.Contains("public async partial global::System.Threading.Tasks.Task<global::Sample.User?> FindByIdAsync(int id)", output);
    }

    private static QueryMethodModel SyncCollectionMethod() =>
        new(
            MethodName: "All",
            Sql: "SELECT id, name, email FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: EquatableArray<MethodSignatureParameter>.Empty,
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel AsyncCollectionMethod() =>
        new(
            MethodName: "AllAsync",
            Sql: "SELECT id, name, email FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: true, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[] { CtSig("ct") }),
            CancellationTokenParamName: "ct",
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel AsyncEnumerableMethod() =>
        new(
            MethodName: "StreamAll",
            Sql: "SELECT id, name, email FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.AsyncEnumerable, "Sample.User", IsAsync: true, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[] { CtSig("ct") }),
            CancellationTokenParamName: "ct",
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel InClauseMethod() =>
        new(
            MethodName: "ByIds",
            Sql: "SELECT id, name, email FROM users WHERE id IN (@ids)",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("ids", "System.Collections.Generic.IEnumerable<int>", ParameterKind.InClauseCollection, IsNullable: false),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("ids", "System.Collections.Generic.IEnumerable<int>"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Sync_Collection_emits_List_initialization_and_while_Read_loop()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, SyncCollectionMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("public partial global::System.Collections.Generic.List<global::Sample.User> All()", output);
        Assert.Contains("var __result = new global::System.Collections.Generic.List<global::Sample.User>();", output);
        Assert.Contains("while (reader.Read())", output);
        Assert.Contains("__result.Add(", output);
        Assert.Contains("return __result;", output);
        Assert.DoesNotContain("await", output);
    }

    [Fact]
    public void Async_Collection_emits_Task_signature_and_await_ReadAsync_loop()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, AsyncCollectionMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("public async partial global::System.Threading.Tasks.Task<global::System.Collections.Generic.List<global::Sample.User>> AllAsync(", output);
        Assert.Contains("await using var cmd", output);
        Assert.Contains("await _connection.OpenAsync(ct).ConfigureAwait(false);", output);
        Assert.Contains("await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);", output);
        Assert.Contains("while (await reader.ReadAsync(ct).ConfigureAwait(false))", output);
        Assert.Contains("return __result;", output);
    }

    [Fact]
    public void AsyncEnumerable_emits_async_partial_with_yield_return()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, AsyncEnumerableMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("public async partial global::System.Collections.Generic.IAsyncEnumerable<global::Sample.User> StreamAll(", output);
        Assert.Contains("await using var cmd", output);
        Assert.Contains("await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);", output);
        Assert.Contains("while (await reader.ReadAsync(ct).ConfigureAwait(false))", output);
        Assert.Contains("yield return new global::Sample.User(", output);
    }

    [Fact]
    public void IN_clause_emits_StringBuilder_with_parameter_loop()
    {
        var writer = new IndentedWriter();

        MethodEmitter.Emit(writer, InClauseMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("var __ids = ids as global::System.Collections.Generic.IReadOnlyList<int>", output);
        Assert.Contains("new global::System.Text.StringBuilder(", output);
        Assert.Contains("\"@ids_\"", output);
        Assert.Contains("__sb.Append(','", output);
        Assert.Contains("cmd.CommandText = __sb.ToString();", output);
        Assert.Contains("p.ParameterName = \"@ids_\" + i;", output);
    }

    [Fact]
    public void Transaction_param_emits_cmd_Transaction_assignment()
    {
        var writer = new IndentedWriter();
        var method = SyncSingleEntityMethod() with
        {
            TransactionParamName = "tx",
            SignatureParameters = new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("id", "int"),
                TxSig("tx"),
            }),
        };

        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("global::System.Data.Common.DbTransaction? tx", output);
        Assert.Contains("if (tx is not null) cmd.Transaction = tx;", output);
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
