using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

/// <summary>
/// v3.3 PR#17 H-11: MethodEmitter が Activity / Metrics の preamble + try/catch/finally を emit するかの構造テスト。
/// Repository クラス名は MethodEmitter 単体テストでは固定で "TestRepo" を渡す前提
/// (RepositoryEmitter 経由のフルパス テストは <see cref="RepositoryEmitterTests"/> 系で別途実施)。
/// </summary>
public class ObservabilityEmitTests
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

    private static QueryMethodModel SyncSingleEntityMethod() =>
        new(
            MethodName: "FindById",
            Sql: "SELECT id, name FROM users WHERE id = @id",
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

    private static QueryMethodModel SyncCollectionMethod() =>
        new(
            MethodName: "FindAll",
            Sql: "SELECT id, name FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: EquatableArray<MethodSignatureParameter>.Empty,
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel SyncScalarMethod() =>
        new(
            MethodName: "Count",
            Sql: "SELECT COUNT(*) FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.Scalar, "int", IsAsync: false, IsNullable: false, IsCollection: false),
            Entity: null,
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: EquatableArray<MethodSignatureParameter>.Empty,
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel SyncNonQueryMethod() =>
        new(
            MethodName: "Delete",
            Sql: "DELETE FROM users WHERE id = @id",
            ReturnShape: new ReturnShape(ReturnShapeKind.Scalar, "int", IsAsync: false, IsNullable: false, IsCollection: false),
            Entity: null,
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

    private static string EmitWithOptions(QueryMethodModel method, NullcoBuildOptions options)
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection", options);
        return writer.ToString();
    }

    // ---------- 計測の開始 ----------

    [Fact]
    public void Default_options_start_a_scope_with_method_dialect_and_operation()
    {
        // 記録する内容は NullcoQueryScopeTests で確かめる
        Assert.Contains("using var scope = global::Nullco.Abstractions.NullcoQueryScope.Start(\"\", \"Count\", \"other\", \"SELECT\");", EmitWithOptions(SyncScalarMethod(), NullcoBuildOptions.Empty));
        Assert.Contains("\"DELETE\");", EmitWithOptions(SyncNonQueryMethod(), NullcoBuildOptions.Empty));
        Assert.Contains("NullcoQueryScope.Start(\"\", \"FindById\", ", EmitWithOptions(SyncSingleEntityMethod(), NullcoBuildOptions.Empty));
    }

    [Fact]
    public void Default_options_record_the_executed_sql()
    {
        // 動的 SQL でも実際に発行される文字列が残るよう、 CommandText を確定した後に記録する
        var output = EmitWithOptions(SyncScalarMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("scope.SetStatement(cmd.CommandText);", output);
        Assert.True(output.IndexOf("cmd.CommandText = ", System.StringComparison.Ordinal) < output.IndexOf("scope.SetStatement(", System.StringComparison.Ordinal));
    }

    [Fact]
    public void Default_options_record_the_exception_and_rethrow()
    {
        var output = GeneratedText.SingleLine(EmitWithOptions(SyncSingleEntityMethod(), NullcoBuildOptions.Empty));

        Assert.Contains("catch (global::System.Exception ex) { scope.Fail(ex); throw; }", output);
    }

    // ---------- AsyncEnumerable ----------

    [Fact]
    public void AsyncEnumerable_has_no_catch_because_yield_return_disallows_it()
    {
        var output = EmitWithOptions(AsyncEnumerableMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("using var scope = ", output);
        Assert.Contains("\"StreamAll\"", output);
        Assert.Contains("yield return", output);
        Assert.Contains("scope.SetRowCount(rowCount);", output);
        Assert.DoesNotContain("catch", output);
    }

    // ---------- 件数 ----------

    [Fact]
    public void Collection_method_records_row_count_before_return()
    {
        Assert.Contains("scope.SetRowCount(result.Count);", EmitWithOptions(SyncCollectionMethod(), NullcoBuildOptions.Empty));
    }

    [Fact]
    public void NonQuery_with_return_records_rows_affected()
    {
        Assert.Contains("scope.SetRowsAffected(result);", EmitWithOptions(SyncNonQueryMethod(), NullcoBuildOptions.Empty));
    }

    // ---------- MSBuild プロパティ ----------

    [Fact]
    public void EmitSqlInActivity_false_skips_db_statement_tag_but_keeps_db_system()
    {
        var options = NullcoBuildOptions.Empty with { EmitSqlInActivity = false };
        var output = EmitWithOptions(SyncScalarMethod(), options);

        Assert.DoesNotContain("SetStatement", output);
        Assert.Contains("NullcoQueryScope.Start(", output);
    }

    [Fact]
    public void EmitObservability_false_skips_all_activity_and_metrics()
    {
        var options = NullcoBuildOptions.Empty with { EmitObservability = false };
        var output = EmitWithOptions(SyncScalarMethod(), options);

        Assert.DoesNotContain("NullcoQueryScope", output);
        Assert.DoesNotContain("scope", output);
    }

    [Fact]
    public void EmitObservability_false_does_not_emit_try_catch_finally_wrapping()
    {
        var options = NullcoBuildOptions.Empty with { EmitObservability = false };
        var output = EmitWithOptions(SyncSingleEntityMethod(), options);

        // observability off の場合は wrapping 自体しない (regression 防止用 escape hatch)
        Assert.DoesNotContain("try", output);
        Assert.DoesNotContain("catch", output);
    }
}
