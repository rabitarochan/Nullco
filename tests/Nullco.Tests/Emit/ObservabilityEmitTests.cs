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

    // ---------- Activity preamble ----------

    [Fact]
    public void Default_options_emit_NullcoActivity_StartActivity_with_method_name()
    {
        var output = EmitWithOptions(SyncScalarMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("global::Nullco.Abstractions.NullcoActivity.Source.StartActivity(\"Count\")", output);
    }

    [Fact]
    public void Default_options_emit_db_system_tag_from_dialect()
    {
        var output = EmitWithOptions(SyncScalarMethod(), NullcoBuildOptions.Empty);

        Assert.Contains(".SetTag(\"db.system\",", output);
    }

    [Fact]
    public void Default_options_emit_db_statement_tag_from_cmd_CommandText()
    {
        // v3.3 PR#17 H-11: db.statement は cmd.CommandText 確定後に値を読んで SetTag するため、
        // 動的 SQL (structural fragment 等) でも実際に発行される文字列が tracer に渡る。
        var output = EmitWithOptions(SyncScalarMethod(), NullcoBuildOptions.Empty);

        Assert.Contains(".SetTag(\"db.statement\", cmd.CommandText)", output);
    }

    [Fact]
    public void Default_options_emit_db_operation_tag_with_SELECT_for_scalar_select()
    {
        var output = EmitWithOptions(SyncScalarMethod(), NullcoBuildOptions.Empty);

        Assert.Contains(".SetTag(\"db.operation\", \"SELECT\")", output);
    }

    [Fact]
    public void Default_options_emit_db_operation_tag_with_DELETE_for_delete()
    {
        var output = EmitWithOptions(SyncNonQueryMethod(), NullcoBuildOptions.Empty);

        Assert.Contains(".SetTag(\"db.operation\", \"DELETE\")", output);
    }

    [Fact]
    public void Default_options_emit_nullco_method_tag()
    {
        var output = EmitWithOptions(SyncSingleEntityMethod(), NullcoBuildOptions.Empty);

        Assert.Contains(".SetTag(\"nullco.method\", \"FindById\")", output);
    }

    [Fact]
    public void Default_options_emit_Stopwatch_and_metric_tags()
    {
        var output = EmitWithOptions(SyncSingleEntityMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("global::System.Diagnostics.Stopwatch.StartNew()", output);
        // metric tags 配列 (dialect, method 名等のタグ)
        Assert.Contains("global::System.Collections.Generic.KeyValuePair<string, object?>", output);
    }

    [Fact]
    public void Default_options_emit_try_catch_finally_for_sync_single_entity()
    {
        var output = EmitWithOptions(SyncSingleEntityMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("try", output);
        Assert.Contains("catch", output);
        Assert.Contains("finally", output);
        Assert.Contains("throw;", output);
    }

    [Fact]
    public void Default_options_emit_QueriesErrors_Add_in_catch_block()
    {
        var output = EmitWithOptions(SyncSingleEntityMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("global::Nullco.Abstractions.NullcoMetrics.QueriesErrors.Add(1,", output);
    }

    [Fact]
    public void Default_options_emit_QueryDuration_Record_in_finally_block()
    {
        var output = EmitWithOptions(SyncSingleEntityMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("global::Nullco.Abstractions.NullcoMetrics.QueryDuration.Record(", output);
        Assert.Contains("global::Nullco.Abstractions.NullcoMetrics.QueriesTotal.Add(1,", output);
    }

    [Fact]
    public void Default_options_emit_SetStatus_Error_in_catch_block()
    {
        var output = EmitWithOptions(SyncSingleEntityMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("SetStatus(global::System.Diagnostics.ActivityStatusCode.Error", output);
        Assert.Contains(".SetTag(\"error\", true)", output);
    }

    // ---------- AsyncEnumerable (try/finally only) ----------

    [Fact]
    public void AsyncEnumerable_emits_try_finally_without_catch_because_yield_return_disallows_catch()
    {
        var output = EmitWithOptions(AsyncEnumerableMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("try", output);
        Assert.Contains("finally", output);
        // yield return がある場合 try/catch は使えない仕様 → catch を emit しない
        // (catch 内の throw; / QueriesErrors.Add も emit 不要)
        Assert.DoesNotContain("catch (global::System.Exception", output);
    }

    [Fact]
    public void AsyncEnumerable_emits_yield_return_inside_try_block()
    {
        var output = EmitWithOptions(AsyncEnumerableMethod(), NullcoBuildOptions.Empty);

        Assert.Contains("yield return", output);
        // try ブロック内に Activity StartActivity がある
        Assert.Contains("StartActivity(\"StreamAll\")", output);
    }

    // ---------- 集計タグ ----------

    [Fact]
    public void Collection_method_emits_nullco_row_count_tag_before_return()
    {
        var output = EmitWithOptions(SyncCollectionMethod(), NullcoBuildOptions.Empty);

        Assert.Contains(".SetTag(\"nullco.row.count\", __result.Count)", output);
    }

    [Fact]
    public void NonQuery_with_return_emits_nullco_rows_affected_tag()
    {
        var output = EmitWithOptions(SyncNonQueryMethod(), NullcoBuildOptions.Empty);

        // ExecuteNonQuery の戻り値 (affected rows) を tag に詰める
        Assert.Contains(".SetTag(\"nullco.rows.affected\"", output);
    }

    // ---------- MSBuild プロパティ ----------

    [Fact]
    public void EmitSqlInActivity_false_skips_db_statement_tag_but_keeps_db_system()
    {
        var options = NullcoBuildOptions.Empty with { EmitSqlInActivity = false };
        var output = EmitWithOptions(SyncScalarMethod(), options);

        Assert.DoesNotContain(".SetTag(\"db.statement\"", output);
        Assert.Contains(".SetTag(\"db.system\"", output);
        Assert.Contains(".SetTag(\"db.operation\"", output);
        Assert.Contains(".SetTag(\"nullco.method\"", output);
    }

    [Fact]
    public void EmitObservability_false_skips_all_activity_and_metrics()
    {
        var options = NullcoBuildOptions.Empty with { EmitObservability = false };
        var output = EmitWithOptions(SyncScalarMethod(), options);

        Assert.DoesNotContain("NullcoActivity", output);
        Assert.DoesNotContain("NullcoMetrics", output);
        Assert.DoesNotContain("Stopwatch", output);
        Assert.DoesNotContain("StartActivity", output);
    }

    [Fact]
    public void EmitObservability_false_does_not_emit_try_catch_finally_wrapping()
    {
        var options = NullcoBuildOptions.Empty with { EmitObservability = false };
        var output = EmitWithOptions(SyncSingleEntityMethod(), options);

        // observability off の場合は wrapping 自体しない (regression 防止用 escape hatch)
        Assert.DoesNotContain("__nullcoActivity", output);
        Assert.DoesNotContain("__nullcoSw", output);
    }
}
