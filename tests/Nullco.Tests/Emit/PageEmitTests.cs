using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

public class PageEmitTests : GeneratorTestBase
{
    // ---------- shared fixtures ----------
    private static EntityShapeModel UserEntity() =>
        new(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding("id", "Id", "int", IsNullable: false),
                new EntityColumnBinding("name", "Name", "string", IsNullable: false),
            }));

    private static MethodSignatureParameter DataSig(string name, string type, bool isNullable = false) =>
        new(name, type, isNullable, MethodSignatureParameterRole.Data, HasEnumeratorCancellation: false, DefaultValueLiteral: null);

    private static MethodSignatureParameter CtSig(string name) =>
        new(name, "System.Threading.CancellationToken", IsNullable: false, MethodSignatureParameterRole.CancellationToken, HasEnumeratorCancellation: false, DefaultValueLiteral: null);

    // ---------- Cycle 1: Page<T> is shipped from Nullco.Abstractions (NOT post-init emitted) ----------
    // v3.0 H-12: Page<T> は Generator が source として emit するのを止め、
    // Nullco.Abstractions アセンブリから提供される runtime 型に切り替わった。

    [Fact]
    public void Page_T_record_is_no_longer_emitted_via_post_init()
    {
        var result = RunGenerator();

        // generator は Nullco.Page.g.cs を post-init 出力しない
        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith("Nullco.Page.g.cs"));
    }

    [Fact]
    public void Page_T_type_lives_in_Nullco_Abstractions_namespace()
    {
        // D-4 (生成コードは Nullco.Abstractions 公開型のみ参照) を担保するため、
        // Page<T> は Nullco.Abstractions namespace から取得できなければならない。
        var pageType = typeof(global::Nullco.Abstractions.Page<>);

        Assert.Equal("Nullco.Abstractions", pageType.Namespace);
        Assert.Equal("Page`1", pageType.Name);
        Assert.True(pageType.IsPublic);
        Assert.True(pageType.IsSealed);
    }

    [Fact]
    public void Page_T_record_has_four_positional_properties_in_canonical_order()
    {
        // Items / TotalCount / PageSize / PageIndex の 4 引数 record。
        // Generator emit (return new global::Nullco.Abstractions.Page<...>(...)) と
        // 引数並びを揃えるための回帰防止テスト。
        var ctors = typeof(global::Nullco.Abstractions.Page<>).GetConstructors();
        var primary = ctors.Single(c => c.GetParameters().Length == 4);
        var parameters = primary.GetParameters();

        Assert.Equal("Items", parameters[0].Name);
        Assert.Equal("TotalCount", parameters[1].Name);
        Assert.Equal("PageSize", parameters[2].Name);
        Assert.Equal("PageIndex", parameters[3].Name);
        Assert.Equal(typeof(int), parameters[1].ParameterType);
        Assert.Equal(typeof(int?), parameters[2].ParameterType);
        Assert.Equal(typeof(int?), parameters[3].ParameterType);
    }

    // ---------- Cycle 2: ReturnShape PageOfEntity 検出 ----------

    [Fact]
    public void Return_type_Page_T_is_classified_as_PageOfEntity_with_element_type()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            namespace Sample;

            public sealed record User(int Id, string Name);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name FROM users")]
                public partial Page<User> Search();
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var generated = driver.GeneratedTrees
            .FirstOrDefault(t => t.FilePath.EndsWith("UserRepository.g.cs"));
        Assert.NotNull(generated);
        var text = generated!.GetText().ToString();
        Assert.Contains("global::Nullco.Abstractions.Page<global::Sample.User>", text);
    }

    // ---------- Cycle 4: pageSize / pageIndex auto-detection from method parameters ----------

    [Fact]
    public void PageOfEntity_method_captures_pageSize_and_pageIndex_param_names()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            namespace Sample;

            public sealed record User(int Id, string Name);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name FROM users")]
                public partial Page<User> Search(int pageSize, int pageIndex);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);
        var text = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("UserRepository.g.cs")).GetText().ToString();

        Assert.Contains("Search(int pageSize, int pageIndex)", text);
        // 後続サイクルで Page record 構築時に pageSize / pageIndex を渡す。今は引数名が
        // QueryMethodModel に拾われていることをコード生成側 (Page 構築の引数渡し) で確認する。
        Assert.Contains("pageSize", text);
        Assert.Contains("pageIndex", text);
    }

    // ---------- Cycle 5: EmitPage emits COUNT subquery using original SQL ----------

    private static QueryMethodModel SyncPageMethod() =>
        new(
            MethodName: "Search",
            Sql: "SELECT id, name FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.PageOfEntity, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: EquatableArray<MethodSignatureParameter>.Empty,
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void EmitPage_emits_COUNT_subquery_around_original_SQL()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("SELECT COUNT(*) FROM (SELECT id, name FROM users) AS __nullco_count_q", output);
        Assert.Contains("ExecuteScalar()", output);
    }

    // ---------- Cycle 6: SELECT 側に dialect の LIMIT/OFFSET が付加される ----------

    private static QueryMethodModel SyncPageMethodWithPaging() =>
        new(
            MethodName: "Search",
            Sql: "SELECT id, name FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.PageOfEntity, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("pageSize", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel("pageIndex", "int", ParameterKind.Scalar, IsNullable: false),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("pageSize", "int"),
                DataSig("pageIndex", "int"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void EmitPage_appends_LIMIT_OFFSET_to_SELECT_when_paging_args_present()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithPaging(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // SELECT 側コマンドの CommandText は 元 SQL + " LIMIT N OFFSET M"
        Assert.Contains("cmd.CommandText = \"SELECT id, name FROM users\" + \" \" + \"LIMIT \" + __limit + \" OFFSET \" + __offset;", output);
        // 引数の値を __limit / __offset に展開
        Assert.Contains("var __limit = pageSize;", output);
        Assert.Contains("var __offset = pageIndex * pageSize;", output);
    }

    // ---------- Cycle 7: Page<T> record constructor passes items/total/pageSize/pageIndex ----------

    [Fact]
    public void EmitPage_passes_pageSize_pageIndex_to_Page_record_constructor()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithPaging(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("return new global::Nullco.Abstractions.Page<global::Sample.User>(__items, __total, (int?)pageSize, (int?)pageIndex);", output);
    }

    [Fact]
    public void EmitPage_passes_null_pageSize_pageIndex_when_no_paging_args()
    {
        // 引数なしでは __limit/__offset を組み立てず、 Page<T> 構築には default(int?) を渡す。
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethod(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.DoesNotContain("LIMIT", output);
        Assert.Contains("return new global::Nullco.Abstractions.Page<global::Sample.User>(__items, __total, default(int?), default(int?));", output);
    }

    // ---------- Cycle 8: snake_case (page_size / page_index) も自動検出 ----------

    private static QueryMethodModel SyncPageMethodWithSnakeCaseArgs() =>
        new(
            MethodName: "Search",
            Sql: "SELECT id, name FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.PageOfEntity, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("page_size", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel("page_index", "int", ParameterKind.Scalar, IsNullable: false),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("page_size", "int"),
                DataSig("page_index", "int"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void EmitPage_detects_snake_case_page_size_and_page_index_args()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithSnakeCaseArgs(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("var __limit = page_size;", output);
        Assert.Contains("var __offset = page_index * page_size;", output);
        Assert.Contains("return new global::Nullco.Abstractions.Page<global::Sample.User>(__items, __total, (int?)page_size, (int?)page_index);", output);
    }

    // ---------- Cycle 9: AutoSELECT (SELECT * → 展開済み列リスト) でも動作 ----------

    [Fact]
    public void EmitPage_works_with_AutoSELECT_expanded_SQL()
    {
        // QueryMethodParser が SELECT * を展開した後のテキストは "SELECT id, name FROM users"
        // のような形になる。 EmitPage は そのテキストを subquery 化するだけなので透過動作する。
        var method = SyncPageMethod() with { Sql = "SELECT id, name FROM users WHERE name LIKE '%a%'" };
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("SELECT COUNT(*) FROM (SELECT id, name FROM users WHERE name LIKE '%a%') AS __nullco_count_q", output);
    }

    // ---------- Cycle 10: 動的 ORDER BY (structural placeholder) を含む SQL ----------

    [Fact]
    public void EmitPage_handles_structural_ORDER_BY_placeholder_in_inner_SQL()
    {
        // 動的 ORDER BY を持つ Collection と同じく、 Page 側でも __sb で組み立ててから二段化したい。
        // v2.3-D 初版では構造的 fragment と IN 句展開は inner SQL の StringBuilder 経由ではなく、
        // CommandText を rewrite 後の SQL から組み立てる。 ここでは "ORDER BY" 後置版を採用。
        var method = SyncPageMethodWithPaging() with
        {
            Sql = "SELECT id, name FROM users ORDER BY {@orderBy}",
            Parameters = new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("pageSize", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel("pageIndex", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel("orderBy", "string", ParameterKind.Scalar, IsNullable: false, ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: true),
            }),
            SignatureParameters = new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("pageSize", "int"),
                DataSig("pageIndex", "int"),
                DataSig("orderBy", "string"),
            }),
        };
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // 動的 fragment は __sb で組み立てて COUNT/SELECT 双方に流用される
        Assert.Contains("ORDER BY ", output);
        Assert.Contains("orderBy", output);
        Assert.Contains("__nullco_count_q", output);
    }

    // ---------- Cycle 11: async page method propagates CancellationToken to both COUNT and SELECT ----------

    private static QueryMethodModel AsyncPageMethodWithPaging() =>
        new(
            MethodName: "SearchAsync",
            Sql: "SELECT id, name FROM users",
            ReturnShape: new ReturnShape(ReturnShapeKind.PageOfEntity, "Sample.User", IsAsync: true, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("pageSize", "int", ParameterKind.Scalar, IsNullable: false),
                new ParameterModel("pageIndex", "int", ParameterKind.Scalar, IsNullable: false),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("pageSize", "int"),
                DataSig("pageIndex", "int"),
                CtSig("ct"),
            }),
            CancellationTokenParamName: "ct",
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void EmitPage_async_propagates_CancellationToken_to_both_COUNT_and_SELECT()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, AsyncPageMethodWithPaging(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("async partial global::System.Threading.Tasks.Task<global::Nullco.Abstractions.Page<global::Sample.User>> SearchAsync(int pageSize, int pageIndex, global::System.Threading.CancellationToken ct)", output);
        Assert.Contains("await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false)", output);
        Assert.Contains("await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false)", output);
        Assert.Contains("await _connection.OpenAsync(ct).ConfigureAwait(false)", output);
    }

    // ---------- Cycle 3: Task<Page<T>> also detected as PageOfEntity (IsAsync=true) ----------

    [Fact]
    public void Return_type_Task_of_Page_T_is_PageOfEntity_with_async_signature()
    {
        var source = """
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;
            using Nullco.Abstractions;

            namespace Sample;

            public sealed record User(int Id, string Name);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name FROM users")]
                public partial Task<Page<User>> SearchAsync();
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var generated = driver.GeneratedTrees
            .FirstOrDefault(t => t.FilePath.EndsWith("UserRepository.g.cs"));
        Assert.NotNull(generated);
        var text = generated!.GetText().ToString();
        Assert.Contains("async partial global::System.Threading.Tasks.Task<global::Nullco.Abstractions.Page<global::Sample.User>> SearchAsync()", text);
    }

    // ---------- Debt 1: Page<T> magic args are excluded from DbParameter binding ----------

    [Fact]
    public void EmitPage_excludes_pageSize_and_pageIndex_from_DbParameter_binding()
    {
        // pageSize / pageIndex は SQL placeholder にも DbParameter にも emit されない
        var method = SyncPageMethodWithPaging() with
        {
            // 既存 fixture を流用 (IsPageMagicArg = false で渡しているので、 明示的に true に書き換え)
            Parameters = new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("pageSize", "int", ParameterKind.Scalar, IsNullable: false, ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: false, IsPageMagicArg: true),
                new ParameterModel("pageIndex", "int", ParameterKind.Scalar, IsNullable: false, ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: false, IsPageMagicArg: true),
            }),
        };

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // 旧来は pPageSize.ParameterName = "@pageSize" が出ていた。 magic 扱いなら 出ないこと
        Assert.DoesNotContain("pPageSize.ParameterName", output);
        Assert.DoesNotContain("pPageIndex.ParameterName", output);
        // でも __limit / __offset には使われている
        Assert.Contains("var __limit = pageSize;", output);
    }

    // ---------- Debt 1: pipeline-level wire — Page<T> Search(pageSize, pageIndex) does not emit NULL005 ----------

    [Fact]
    public void Pipeline_Page_with_magic_args_does_not_emit_NULL005()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            namespace Sample;

            public sealed record User(int Id, string Name);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name FROM users")]
                public partial Page<User> Search(int pageSize, int pageIndex);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var generatorDiagnostics = driver.Results.SelectMany(r => r.Diagnostics).ToArray();
        Assert.DoesNotContain(generatorDiagnostics, d => d.Id == "NULL005");
    }

    // ---------- Debt 2: Page<T> + SqlRewriter integration (IN clause + structural fragment) ----------

    private static QueryMethodModel SyncPageMethodWithInClause() =>
        new(
            MethodName: "Search",
            Sql: "SELECT id, name FROM users WHERE status IN (@statuses)",
            ReturnShape: new ReturnShape(ReturnShapeKind.PageOfEntity, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("statuses", "System.Collections.Generic.IEnumerable<string>", ParameterKind.InClauseCollection, IsNullable: false),
                new ParameterModel("pageSize", "int", ParameterKind.Scalar, IsNullable: false, ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: false, IsPageMagicArg: true),
                new ParameterModel("pageIndex", "int", ParameterKind.Scalar, IsNullable: false, ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: false, IsPageMagicArg: true),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("statuses", "System.Collections.Generic.IEnumerable<string>"),
                DataSig("pageSize", "int"),
                DataSig("pageIndex", "int"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Page_with_IN_clause_emits_StringBuilder_for_count_command()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithInClause(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // COUNT subquery 部分にも StringBuilder 経由の動的 SQL が組み立てられている
        Assert.Contains("__nullco_count_q", output);
        // IN ( + ループ + ) が COUNT 側に存在
        var idx = output.IndexOf("__nullco_count_q", System.StringComparison.Ordinal);
        var before = output.Substring(0, idx);
        Assert.Contains("StringBuilder", before);
        Assert.Contains("IN (", before);
    }

    [Fact]
    public void Page_with_IN_clause_emits_StringBuilder_for_select_command()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithInClause(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // SELECT 側 (// SELECT 以降) でも __sb + LIMIT/OFFSET 連結
        var idx = output.IndexOf("// SELECT", System.StringComparison.Ordinal);
        Assert.True(idx > 0, "// SELECT block not found");
        var after = output.Substring(idx);
        Assert.Contains("__sb.ToString() + \" \" + \"LIMIT \" + __limit + \" OFFSET \" + __offset", after);
        Assert.Contains("IN (", after);
        // SELECT 側にも IN 句展開のパラメータループ
        Assert.Contains("p.ParameterName = \"@statuses_\"", after);
    }

    private static QueryMethodModel SyncPageMethodWithStructural() =>
        new(
            MethodName: "Search",
            Sql: "SELECT id, name FROM users ORDER BY {@orderBy}",
            ReturnShape: new ReturnShape(ReturnShapeKind.PageOfEntity, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("orderBy", "string", ParameterKind.Scalar, IsNullable: false, ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: true),
                new ParameterModel("pageSize", "int", ParameterKind.Scalar, IsNullable: false, ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: false, IsPageMagicArg: true),
                new ParameterModel("pageIndex", "int", ParameterKind.Scalar, IsNullable: false, ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty, IsEnum: false, IsStructuralFragment: false, IsPageMagicArg: true),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                DataSig("orderBy", "string"),
                DataSig("pageSize", "int"),
                DataSig("pageIndex", "int"),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Page_with_structural_placeholder_concatenates_in_count_command()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithStructural(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        var idx = output.IndexOf("__nullco_count_q", System.StringComparison.Ordinal);
        Assert.True(idx > 0, "COUNT block not found");
        var before = output.Substring(0, idx);
        // structural は __sb.Append(orderBy) で連結される
        Assert.Contains("__sb.Append(orderBy)", before);
    }

    [Fact]
    public void Page_with_structural_placeholder_concatenates_in_select_command()
    {
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithStructural(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        var idx = output.IndexOf("// SELECT", System.StringComparison.Ordinal);
        Assert.True(idx > 0, "// SELECT block not found");
        var after = output.Substring(idx);
        Assert.Contains("__sb.Append(orderBy)", after);
        // SELECT 側は LIMIT/OFFSET も付加
        Assert.Contains("\"LIMIT \" + __limit + \" OFFSET \" + __offset", after);
    }

    [Fact]
    public void Page_with_IN_clause_does_not_double_bind_DbParameters_in_each_block()
    {
        // SELECT/COUNT それぞれの BeginBlock 内で IN 句 expansion ループが 1 度ずつ emit され、
        // SELECT 側に余分な COUNT 用ループが混入しないことを確認 (`__statuses` ローカル衝突回避は BeginBlock 任せ)。
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithInClause(), DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // var __statuses = ... が COUNT と SELECT で 1 回ずつ = 合計 2 回
        var matches = System.Text.RegularExpressions.Regex.Matches(output, @"var __statuses\s*=");
        Assert.Equal(2, matches.Count);
    }

    // ---------- N-5: COUNT wrap で末尾 ORDER BY を除去 ----------

    [Fact]
    public void EmitPage_strips_trailing_ORDER_BY_from_COUNT_subquery_static_sql()
    {
        // COUNT wrap 用の派生クエリ (SELECT COUNT(*) FROM (...)) は subquery 内の ORDER BY が
        // SqlServer / PostgreSql 等で意味を持たない (TOP/OFFSET 無しでは) ため、 余分なソートを
        // 防ぐべく ORDER BY を除去する。 SELECT 側 (本体) の ORDER BY は当然そのまま残す。
        var method = SyncPageMethod() with { Sql = "SELECT id, name FROM users ORDER BY id" };
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // COUNT subquery 内には ORDER BY が残らない
        Assert.Contains("SELECT COUNT(*) FROM (SELECT id, name FROM users) AS __nullco_count_q", output);
        Assert.DoesNotContain("FROM (SELECT id, name FROM users ORDER BY id) AS __nullco_count_q", output);
    }

    [Fact]
    public void EmitPage_preserves_subquery_ORDER_BY_inside_inner_select()
    {
        // 内側 ORDER BY (サブクエリ内) は末尾扱いされず、 COUNT wrap でも保持される
        var method = SyncPageMethod() with
        {
            Sql = "SELECT id, name FROM users WHERE id IN (SELECT id FROM perms ORDER BY priority)",
        };
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains(
            "SELECT COUNT(*) FROM (SELECT id, name FROM users WHERE id IN (SELECT id FROM perms ORDER BY priority)) AS __nullco_count_q",
            output);
    }

    [Fact]
    public void EmitPage_strips_trailing_ORDER_BY_keeps_main_SELECT_intact()
    {
        // 本体 SELECT 側の cmd.CommandText は元 SQL (ORDER BY 含む) のまま残る
        var method = SyncPageMethodWithPaging() with
        {
            Sql = "SELECT id, name FROM users ORDER BY name ASC, id DESC",
        };
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");

        var output = writer.ToString();
        // COUNT 側からは ORDER BY が消える
        Assert.Contains(
            "SELECT COUNT(*) FROM (SELECT id, name FROM users) AS __nullco_count_q",
            output);
        // SELECT 側の本体 SQL には ORDER BY が残り、 末尾に LIMIT/OFFSET が連結される
        var selectIdx = output.IndexOf("// SELECT", System.StringComparison.Ordinal);
        Assert.True(selectIdx > 0);
        var selectPart = output.Substring(selectIdx);
        Assert.Contains(
            "cmd.CommandText = \"SELECT id, name FROM users ORDER BY name ASC, id DESC\" + \" \" + \"LIMIT \" + __limit + \" OFFSET \" + __offset;",
            selectPart);
    }

    // ---------- v3.4 hotfix-A: Oracle dialect は subquery alias の AS keyword を省略 ----------

    [Fact]
    public void EmitPage_omits_AS_keyword_before_subquery_alias_on_Oracle_dialect_static_sql()
    {
        // Oracle は subquery (derived table) alias の前に AS keyword を許容しない (ORA-03048)。
        // IDialect.SubqueryAliasUsesAs = false を反映し、 COUNT-wrap は
        // "SELECT COUNT(*) FROM (...) "__nullco_count_q"" を emit する (AS なし)。
        // 加えて Oracle は unquoted identifier がアンダースコア始まりを許容しない (ORA-00911) ため、
        // dialect.QuoteIdentifier で wrap した形 ("__nullco_count_q") を emit する。
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethod(), OracleDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("SELECT COUNT(*) FROM (SELECT id, name FROM users) \\\"__nullco_count_q\\\"", output);
        Assert.DoesNotContain("AS __nullco_count_q", output);
        Assert.DoesNotContain("AS \\\"__nullco_count_q\\\"", output);
    }

    [Fact]
    public void EmitPage_omits_AS_keyword_before_subquery_alias_on_Oracle_dialect_dynamic_sql()
    {
        // 動的 SQL (IN 句展開) を含む Page<T> でも Oracle では AS keyword を省略 + alias を quote する。
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethodWithInClause(), OracleDialect.Instance, "_connection");

        var output = writer.ToString();
        // 動的 SQL では __sb.ToString() を subquery として COUNT-wrap する
        Assert.Contains("\"SELECT COUNT(*) FROM (\" + __sb.ToString() + \") \\\"__nullco_count_q\\\"\"", output);
        Assert.DoesNotContain("\") AS __nullco_count_q\"", output);
        Assert.DoesNotContain("\") AS \\\"__nullco_count_q\\\"\"", output);
    }

    [Fact]
    public void EmitPage_keeps_AS_keyword_on_SqlServer_dialect()
    {
        // 三角測量: SqlServer / Sqlite / PostgreSql / Default は SubqueryAliasUsesAs = true を維持。
        // 既存挙動 (AS __nullco_count_q) を変えないことを確認する。
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethod(), SqlServerDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("SELECT COUNT(*) FROM (SELECT id, name FROM users) AS __nullco_count_q", output);
    }

    [Fact]
    public void EmitPage_keeps_AS_keyword_on_PostgreSql_dialect()
    {
        // PostgreSql は derived table alias の AS を必須化しているため、 必ず AS を emit する。
        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, SyncPageMethod(), PostgreSqlDialect.Instance, "_connection");

        var output = writer.ToString();
        Assert.Contains("SELECT COUNT(*) FROM (SELECT id, name FROM users) AS __nullco_count_q", output);
    }

    [Fact]
    public void Generated_Page_T_method_compiles_without_CS_errors()
    {
        var source = """
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;
            using Nullco.Abstractions;

            namespace Sample;

            public sealed record User(int Id, string Name);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name FROM users WHERE name LIKE @name")]
                public partial Task<Page<User>> SearchAsync(string name, int pageSize, int pageIndex);
            }
            """;

        var (_, diagnostics) = RunGeneratorWithDiagnostics(source);

        var errors = diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS"))
            .Select(d => d.Id + ": " + d.GetMessage())
            .ToList();
        Assert.True(errors.Count == 0, "Expected no CS errors but found: " + string.Join(" | ", errors));
    }
}
