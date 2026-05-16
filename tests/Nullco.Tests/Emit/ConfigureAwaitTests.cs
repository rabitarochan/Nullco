using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

public class ConfigureAwaitTests
{
    private static EntityShapeModel UserEntity() =>
        new(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding("id", "Id", "int", IsNullable: false),
                new EntityColumnBinding("name", "Name", "string", IsNullable: false),
            }));

    private static MethodSignatureParameter DataSig(string name, string type) =>
        new(name, type, IsNullable: false, MethodSignatureParameterRole.Data, HasEnumeratorCancellation: false, DefaultValueLiteral: null);

    private static MethodSignatureParameter CtSig(string name) =>
        new(name, "System.Threading.CancellationToken", IsNullable: false, MethodSignatureParameterRole.CancellationToken, HasEnumeratorCancellation: false, DefaultValueLiteral: null);

    private static QueryMethodModel AsyncSingleEntityMethod() =>
        new(
            MethodName: "FindByIdAsync",
            Sql: "SELECT id, name FROM users WHERE id = @id",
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

    private static QueryMethodModel AsyncCollectionMethod() =>
        new(
            MethodName: "AllAsync",
            Sql: "SELECT id, name FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: true, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[] { CtSig("ct") }),
            CancellationTokenParamName: "ct",
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel AsyncScalarMethod() =>
        new(
            MethodName: "CountAsync",
            Sql: "SELECT COUNT(*) FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.Scalar, "int", IsAsync: true, IsNullable: false, IsCollection: false),
            Entity: null,
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[] { CtSig("ct") }),
            CancellationTokenParamName: "ct",
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel AsyncTaskNonQueryMethod() =>
        new(
            MethodName: "DeleteAsync",
            Sql: "DELETE FROM users WHERE id = @id",
            ReturnShape: new ReturnShape(ReturnShapeKind.Task, string.Empty, IsAsync: true, IsNullable: false, IsCollection: false),
            Entity: null,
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

    private static QueryMethodModel AsyncEnumerableMethod() =>
        new(
            MethodName: "StreamAll",
            Sql: "SELECT id, name FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.AsyncEnumerable, "Sample.User", IsAsync: true, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                new MethodSignatureParameter("ct", "System.Threading.CancellationToken", IsNullable: false, MethodSignatureParameterRole.CancellationToken, HasEnumeratorCancellation: true, DefaultValueLiteral: null),
            }),
            CancellationTokenParamName: "ct",
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Default_option_emits_ConfigureAwait_false_for_OpenAsync()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, AsyncSingleEntityMethod(), DefaultDialect.Instance, "_connection", NullcoBuildOptions.Empty);

        var output = writer.ToString();
        Assert.Contains("await _connection.OpenAsync(ct).ConfigureAwait(false);", output);
    }

    [Fact]
    public void Default_option_emits_ConfigureAwait_false_for_ExecuteReaderAsync()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, AsyncCollectionMethod(), DefaultDialect.Instance, "_connection", NullcoBuildOptions.Empty);

        var output = writer.ToString();
        Assert.Contains("await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);", output);
        Assert.Contains("while (await reader.ReadAsync(ct).ConfigureAwait(false))", output);
    }

    [Fact]
    public void When_option_ConfigureAwait_is_true_OpenAsync_does_not_emit_ConfigureAwait()
    {
        var writer = new IndentedWriter();
        var options = new NullcoBuildOptions(DefaultDialect: null, NamingConvention: null, ConfigureAwait: true);

        MethodEmitter.Emit(writer, AsyncSingleEntityMethod(), DefaultDialect.Instance, "_connection", options);

        var output = writer.ToString();
        Assert.DoesNotContain(".ConfigureAwait(false)", output);
        // しかし await 自体は残る
        Assert.Contains("await _connection.OpenAsync(ct);", output);
        Assert.Contains("await using var reader = await cmd.ExecuteReaderAsync(global::System.Data.CommandBehavior.SingleRow, ct);", output);
        Assert.Contains("if (!await reader.ReadAsync(ct)) return null;", output);
    }

    [Fact]
    public void When_option_ConfigureAwait_is_true_Collection_path_does_not_emit_ConfigureAwait()
    {
        var writer = new IndentedWriter();
        var options = new NullcoBuildOptions(DefaultDialect: null, NamingConvention: null, ConfigureAwait: true);

        MethodEmitter.Emit(writer, AsyncCollectionMethod(), DefaultDialect.Instance, "_connection", options);

        var output = writer.ToString();
        Assert.DoesNotContain(".ConfigureAwait(false)", output);
        Assert.Contains("await using var reader = await cmd.ExecuteReaderAsync(ct);", output);
        Assert.Contains("while (await reader.ReadAsync(ct))", output);
    }

    [Fact]
    public void Default_option_emits_ConfigureAwait_for_ExecuteScalarAsync()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, AsyncScalarMethod(), DefaultDialect.Instance, "_connection", NullcoBuildOptions.Empty);

        var output = writer.ToString();
        Assert.Contains("await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);", output);
    }

    [Fact]
    public void Default_option_emits_ConfigureAwait_for_ExecuteNonQueryAsync()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, AsyncTaskNonQueryMethod(), DefaultDialect.Instance, "_connection", NullcoBuildOptions.Empty);

        var output = writer.ToString();
        Assert.Contains("await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);", output);
    }

    [Fact]
    public void When_option_ConfigureAwait_is_true_Scalar_does_not_emit_ConfigureAwait()
    {
        var writer = new IndentedWriter();
        var options = new NullcoBuildOptions(DefaultDialect: null, NamingConvention: null, ConfigureAwait: true);

        MethodEmitter.Emit(writer, AsyncScalarMethod(), DefaultDialect.Instance, "_connection", options);

        var output = writer.ToString();
        Assert.DoesNotContain(".ConfigureAwait(false)", output);
        Assert.Contains("await cmd.ExecuteScalarAsync(ct);", output);
    }

    [Fact]
    public void When_option_ConfigureAwait_is_true_NonQuery_does_not_emit_ConfigureAwait()
    {
        var writer = new IndentedWriter();
        var options = new NullcoBuildOptions(DefaultDialect: null, NamingConvention: null, ConfigureAwait: true);

        MethodEmitter.Emit(writer, AsyncTaskNonQueryMethod(), DefaultDialect.Instance, "_connection", options);

        var output = writer.ToString();
        Assert.DoesNotContain(".ConfigureAwait(false)", output);
        Assert.Contains("await cmd.ExecuteNonQueryAsync(ct);", output);
    }

    [Fact]
    public void When_option_ConfigureAwait_is_true_AsyncEnumerable_does_not_emit_ConfigureAwait()
    {
        var writer = new IndentedWriter();
        var options = new NullcoBuildOptions(DefaultDialect: null, NamingConvention: null, ConfigureAwait: true);

        MethodEmitter.Emit(writer, AsyncEnumerableMethod(), DefaultDialect.Instance, "_connection", options);

        var output = writer.ToString();
        Assert.DoesNotContain(".ConfigureAwait(false)", output);
        Assert.Contains("await using var reader = await cmd.ExecuteReaderAsync(ct);", output);
        Assert.Contains("while (await reader.ReadAsync(ct))", output);
    }
}
