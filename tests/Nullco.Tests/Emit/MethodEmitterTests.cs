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
            ReturnShape = new ReturnShape(ReturnShapeKind.Unknown, string.Empty, IsAsync: false, IsNullable: false, IsCollection: false),
            Entity = null,
        };

        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        Assert.Equal(string.Empty, writer.ToString());
    }

    private static QueryMethodModel ScalarCountMethod() =>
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

    private static QueryMethodModel NonQueryDeleteMethod() =>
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

    private static QueryMethodModel AsyncTaskUpdateMethod() =>
        new(
            MethodName: "UpdateNameAsync",
            Sql: "UPDATE users SET name = @name WHERE id = @id",
            ReturnShape: new ReturnShape(ReturnShapeKind.Task, string.Empty, IsAsync: true, IsNullable: false, IsCollection: false),
            Entity: null,
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel("name", "string", ParameterKind.Scalar, IsNullable: false),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("id", "int"),
                DataSig("name", "string"),
                CtSig("ct"),
            }),
            CancellationTokenParamName: "ct",
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    private static QueryMethodModel PocoInsertMethod() =>
        new(
            MethodName: "Insert",
            Sql: "INSERT INTO users (id, name, email) VALUES (@id, @name, @email)",
            ReturnShape: new ReturnShape(ReturnShapeKind.Scalar, "int", IsAsync: false, IsNullable: false, IsCollection: false),
            Entity: null,
            Parameters: new EquatableArray<ParameterModel>(new[]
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
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("user", "Sample.User"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Scalar_select_emits_ExecuteScalar_with_cast()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, ScalarCountMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("public partial int Count()", output);
        Assert.Contains("cmd.CommandText = \"SELECT COUNT(*) FROM users\";", output);
        Assert.Contains("var __result = cmd.ExecuteScalar();", output);
        Assert.Contains("if (__result is null or global::System.DBNull) throw new global::System.InvalidOperationException(", output);
        Assert.Contains("return (int)global::System.Convert.ChangeType(__result, typeof(int), global::System.Globalization.CultureInfo.InvariantCulture);", output);
    }

    [Fact]
    public void Scalar_nullable_string_returns_null_on_DBNull()
    {
        var writer = new IndentedWriter();
        var method = ScalarCountMethod() with
        {
            MethodName = "FindName",
            Sql = "SELECT name FROM users WHERE id = @id",
            ReturnShape = new ReturnShape(ReturnShapeKind.Scalar, "string", IsAsync: false, IsNullable: true, IsCollection: false),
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
        Assert.Contains("public partial string? FindName(int id)", output);
        Assert.Contains("var __result = cmd.ExecuteScalar();", output);
        Assert.Contains("if (__result is null or global::System.DBNull) return default(string?);", output);
        Assert.Contains("return (string)__result;", output);
        Assert.DoesNotContain("ChangeType(__result, typeof(string)", output);
    }

    [Fact]
    public void Int_returning_method_with_non_select_sql_emits_ExecuteNonQuery()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, NonQueryDeleteMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("public partial int Delete(int id)", output);
        Assert.Contains("cmd.CommandText = \"DELETE FROM users WHERE id = @id\";", output);
        Assert.Contains("return cmd.ExecuteNonQuery();", output);
        Assert.DoesNotContain("ExecuteScalar", output);
    }

    [Fact]
    public void Async_Task_returning_method_emits_ExecuteNonQueryAsync_without_return()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, AsyncTaskUpdateMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("public async partial global::System.Threading.Tasks.Task UpdateNameAsync(int id, string name, global::System.Threading.CancellationToken ct)", output);
        Assert.Contains("await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);", output);
        Assert.DoesNotContain("return ", output);
    }

    [Fact]
    public void Poco_parameter_expanded_into_separate_bindings_in_generated_code()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, PocoInsertMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("public partial int Insert(global::Sample.User user)", output);
        Assert.Contains("pUser_Id.ParameterName = \"@id\";", output);
        Assert.Contains("pUser_Id.Value = user.Id;", output);
        Assert.Contains("pUser_Email.Value = (object?)user.Email ?? global::System.DBNull.Value;", output);
        Assert.Contains("return cmd.ExecuteNonQuery();", output);
    }

    // ---------- Structural placeholder ({@xxx}) ----------

    private static QueryMethodModel SingleStructuralMethod() =>
        new(
            MethodName: "AllOrdered",
            Sql: "SELECT id, name, email FROM users ORDER BY {@orderBy}",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel(
                    "orderBy", "string", ParameterKind.Scalar, IsNullable: false,
                    ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty,
                    IsEnum: false,
                    IsStructuralFragment: true),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("orderBy", "string"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Method_with_structural_placeholder_concatenates_argument_into_SQL()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SingleStructuralMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // SQL は動的構築されるため StringBuilder を使う
        Assert.Contains("new global::System.Text.StringBuilder", output);
        // 前段の prefix (静的)
        Assert.Contains("\"SELECT id, name, email FROM users ORDER BY \"", output);
        // structural fragment 部分は引数値が連結される (識別子そのもの)
        Assert.Contains("__sb.Append(orderBy);", output);
        // 構築結果が CommandText に
        Assert.Contains("cmd.CommandText = __sb.ToString();", output);
        // 構造フラグメント引数は DbParameter として作られない
        Assert.DoesNotContain("pOrderBy.ParameterName", output);
        // {@orderBy} がリテラルに残らない
        Assert.DoesNotContain("{@orderBy}", output);
    }

    private static QueryMethodModel StructuralWithScalarMethod() =>
        new(
            MethodName: "FindOrdered",
            Sql: "SELECT id, name, email FROM users WHERE id = @id ORDER BY {@orderBy}",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel(
                    "orderBy", "string", ParameterKind.Scalar, IsNullable: false,
                    ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty,
                    IsEnum: false,
                    IsStructuralFragment: true),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("id", "int"),
                DataSig("orderBy", "string"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Method_combines_structural_placeholder_with_regular_parameter()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, StructuralWithScalarMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // 通常 @id は DbParameter としてバインドされる
        Assert.Contains("pId.ParameterName = \"@id\";", output);
        Assert.Contains("pId.Value = id;", output);
        // {@orderBy} は識別子断片として連結される
        Assert.Contains("__sb.Append(orderBy);", output);
        // orderBy は DbParameter にならない
        Assert.DoesNotContain("pOrderBy.ParameterName", output);
        // SQL の "ORDER BY " までは静的 prefix
        Assert.Contains("ORDER BY \"", output);
    }

    private static QueryMethodModel TwoStructuralMethod() =>
        new(
            MethodName: "OrderedTop",
            Sql: "SELECT id, name, email FROM users ORDER BY {@orderBy} LIMIT {@top}",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("orderBy", "string", ParameterKind.Scalar, IsNullable: false,
                    ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: true),
                new ParameterModel("top", "string", ParameterKind.Scalar, IsNullable: false,
                    ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: true),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("orderBy", "string"),
                DataSig("top", "string"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Method_with_multiple_structural_placeholders_emits_correct_concatenation()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, TwoStructuralMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // 両方の引数が連結される
        Assert.Contains("__sb.Append(orderBy);", output);
        Assert.Contains("__sb.Append(top);", output);
        // 順序: orderBy が先、 top が後
        var pOrder = output.IndexOf("__sb.Append(orderBy);", System.StringComparison.Ordinal);
        var pTop = output.IndexOf("__sb.Append(top);", System.StringComparison.Ordinal);
        Assert.True(pOrder >= 0 && pTop >= 0);
        Assert.True(pOrder < pTop);
        // 中間の " LIMIT " も append される
        Assert.Contains("\" LIMIT \"", output);
        Assert.DoesNotContain("{@", output);
    }

    private static QueryMethodModel InClausePlusStructuralMethod() =>
        new(
            MethodName: "ByIdsOrdered",
            Sql: "SELECT id, name, email FROM users WHERE id IN (@ids) ORDER BY {@orderBy}",
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("ids", "System.Collections.Generic.IEnumerable<int>", ParameterKind.InClauseCollection, IsNullable: false),
                new ParameterModel("orderBy", "string", ParameterKind.Scalar, IsNullable: false,
                    ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: true),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("ids", "System.Collections.Generic.IEnumerable<int>"),
                DataSig("orderBy", "string"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Method_combines_structural_placeholder_with_IN_clause_expansion()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, InClausePlusStructuralMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // IN 展開
        Assert.Contains("var __ids = ids as global::System.Collections.Generic.IReadOnlyList<int>", output);
        Assert.Contains("\"@ids_\"", output);
        Assert.Contains("p.ParameterName = \"@ids_\" + i;", output);
        // structural 連結
        Assert.Contains("__sb.Append(orderBy);", output);
        // 出力順: IN 展開 ループ → ORDER BY prefix → orderBy append
        var pInLoop = output.IndexOf("\"@ids_\"", System.StringComparison.Ordinal);
        var pStructAppend = output.IndexOf("__sb.Append(orderBy);", System.StringComparison.Ordinal);
        Assert.True(pInLoop < pStructAppend);
        // orderBy は DbParameter にならない
        Assert.DoesNotContain("pOrderBy.ParameterName", output);
        Assert.DoesNotContain("{@", output);
    }
}
