using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class ParameterBinderTests
{
    private static (IMethodSymbol Method, Compilation Compilation) Compile(string body)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Data.Common;
            using System.Threading;
            using System.Threading.Tasks;

            public class C
            {
                {{body}}
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create(
            "P",
            new[] { tree },
            Net80.References.All,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var type = (INamedTypeSymbol)compilation.GetSymbolsWithName("C").Single();
        var method = type.GetMembers().OfType<IMethodSymbol>().First(m => m.MethodKind == MethodKind.Ordinary);
        return (method, compilation);
    }

    [Fact]
    public void Scalar_parameters_matching_placeholders_are_classified_Scalar()
    {
        var (m, c) = Compile("public void M(int id, string name) {}");
        var sql = "SELECT * FROM t WHERE id = @id AND name = @name";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Equal(2, result.Parameters.Length);
        Assert.All(result.Parameters, p => Assert.Equal(ParameterKind.Scalar, p.Kind));
        Assert.Null(result.CancellationTokenParamName);
        Assert.Null(result.TransactionParamName);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void CancellationToken_is_detected_and_excluded_from_Parameters()
    {
        var (m, c) = Compile("public void M(int id, CancellationToken ct) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE id = @id", c, default);

        Assert.Equal("ct", result.CancellationTokenParamName);
        Assert.Single(result.Parameters);
        Assert.Equal("id", result.Parameters[0].Name);
    }

    [Fact]
    public void DbTransaction_is_detected_and_excluded_from_Parameters()
    {
        var (m, c) = Compile("public void M(int id, DbTransaction? tx) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE id = @id", c, default);

        Assert.Equal("tx", result.TransactionParamName);
        Assert.Single(result.Parameters);
        Assert.Equal("id", result.Parameters[0].Name);
    }

    [Fact]
    public void Multiple_DbTransaction_emits_NULL007_diagnostic()
    {
        var (m, c) = Compile("public void M(DbTransaction? a, DbTransaction? b) {}");

        var result = ParameterBinder.Bind(m, "SELECT 1", c, default);

        Assert.Single(result.Diagnostics);
        Assert.Equal("NULL007", result.Diagnostics[0].Descriptor.Id);
    }

    [Fact]
    public void Unmatched_collection_parameter_is_classified_InClauseCollection()
    {
        var (m, c) = Compile("public void M(IEnumerable<int> ids) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE id IN (@ids)", c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.InClauseCollection, result.Parameters[0].Kind);
    }

    [Fact]
    public void Matched_collection_when_placeholder_exists_still_InClauseCollection_for_iterables()
    {
        var (m, c) = Compile("public void M(List<int> ids) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE id IN (@ids)", c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.InClauseCollection, result.Parameters[0].Kind);
    }

    [Fact]
    public void Scalar_string_is_not_classified_as_collection()
    {
        var (m, c) = Compile("public void M(string name) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE name = @name", c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.Scalar, result.Parameters[0].Kind);
    }

    private static (IMethodSymbol Method, Compilation Compilation) CompileWithUserType(string body)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Data.Common;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed record User(int Id, string Name, string? Email);

            public class C
            {
                {{body}}
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create(
            "P",
            new[] { tree },
            Net80.References.All,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var type = (INamedTypeSymbol)compilation.GetSymbolsWithName("C").Single();
        var method = type.GetMembers().OfType<IMethodSymbol>().First(m => m.MethodKind == MethodKind.Ordinary);
        return (method, compilation);
    }

    [Fact]
    public void POCO_parameter_is_classified_Poco_and_expanded_into_properties()
    {
        var (m, c) = CompileWithUserType("public void M(User user) {}");
        var sql = "INSERT INTO users (id, name, email) VALUES (@id, @name, @email)";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Single(result.Parameters);
        var p = result.Parameters[0];
        Assert.Equal(ParameterKind.Poco, p.Kind);
        Assert.Equal("user", p.Name);
        Assert.Equal(3, p.ExpandedProperties.Length);

        var sqlNames = p.ExpandedProperties.ToArray().Select(b => b.SqlName).ToArray();
        Assert.Contains("id", sqlNames);
        Assert.Contains("name", sqlNames);
        Assert.Contains("email", sqlNames);

        var id = p.ExpandedProperties.ToArray().Single(b => b.SqlName == "id");
        Assert.Equal("user.Id", id.AccessExpression);
        Assert.Equal("int", id.TypeFullName);
        Assert.False(id.IsNullable);

        var email = p.ExpandedProperties.ToArray().Single(b => b.SqlName == "email");
        Assert.True(email.IsNullable);
    }

    [Fact]
    public void POCO_with_name_matching_placeholder_is_treated_as_scalar_not_poco()
    {
        var (m, c) = CompileWithUserType("public void M(User user) {}");
        var sql = "SELECT 1 FROM t WHERE k = @user";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.Scalar, result.Parameters[0].Kind);
        Assert.True(result.Parameters[0].ExpandedProperties.Length == 0);
    }

    [Fact]
    public void Enum_scalar_parameter_marks_IsEnum_true()
    {
        var source = """
            using System.Threading;
            public enum Status { Active = 1, Inactive = 2 }
            public class C { public void M(Status status) {} }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create(
            "P",
            new[] { tree },
            Net80.References.All,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var type = (INamedTypeSymbol)compilation.GetSymbolsWithName("C").Single();
        var method = type.GetMembers().OfType<IMethodSymbol>().First(m => m.MethodKind == MethodKind.Ordinary);

        var result = ParameterBinder.Bind(method, "UPDATE t SET status = @status", compilation, default);

        Assert.Single(result.Parameters);
        Assert.True(result.Parameters[0].IsEnum);
    }

    [Fact]
    public void Non_enum_scalar_parameter_keeps_IsEnum_false()
    {
        var (m, c) = Compile("public void M(int id) {}");

        var result = ParameterBinder.Bind(m, "SELECT 1 FROM t WHERE id = @id", c, default);

        Assert.Single(result.Parameters);
        Assert.False(result.Parameters[0].IsEnum);
    }

    [Fact]
    public void Enum_property_inside_POCO_marks_PocoPropertyBinding_IsEnum_true()
    {
        var source = """
            public enum Status { Active = 1, Inactive = 2 }
            public class User
            {
                public int Id { get; init; }
                public Status Status { get; init; }
            }
            public class C { public void M(User user) {} }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create(
            "P",
            new[] { tree },
            Net80.References.All,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var type = (INamedTypeSymbol)compilation.GetSymbolsWithName("C").Single();
        var method = type.GetMembers().OfType<IMethodSymbol>().First(m => m.MethodKind == MethodKind.Ordinary);

        var result = ParameterBinder.Bind(method, "INSERT INTO t (id, status) VALUES (@id, @status)", compilation, default);

        var p = result.Parameters[0];
        Assert.Equal(ParameterKind.Poco, p.Kind);
        var status = p.ExpandedProperties.ToArray().Single(b => b.SqlName == "status");
        Assert.True(status.IsEnum);
        var id = p.ExpandedProperties.ToArray().Single(b => b.SqlName == "id");
        Assert.False(id.IsEnum);
    }

    [Fact]
    public void POCO_expansion_filters_to_properties_present_in_sql()
    {
        var (m, c) = CompileWithUserType("public void M(User user) {}");
        var sql = "UPDATE users SET name = @name WHERE id = @id";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Equal(ParameterKind.Poco, result.Parameters[0].Kind);
        Assert.Equal(2, result.Parameters[0].ExpandedProperties.Length);
        var sqlNames = result.Parameters[0].ExpandedProperties.ToArray().Select(b => b.SqlName).ToArray();
        Assert.DoesNotContain("email", sqlNames);
    }

    // ---------- Structural fragment ({@xxx}) ----------

    [Fact]
    public void Structural_fragment_parameter_is_marked_IsStructuralFragment_true()
    {
        var (m, c) = Compile("public void M(int id, string orderBy) {}");
        var sql = "SELECT * FROM users WHERE id = @id ORDER BY {@orderBy}";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Equal(2, result.Parameters.Length);
        var idParam = result.Parameters.ToArray().Single(p => p.Name == "id");
        var orderByParam = result.Parameters.ToArray().Single(p => p.Name == "orderBy");
        Assert.False(idParam.IsStructuralFragment);
        Assert.True(orderByParam.IsStructuralFragment);
    }

    [Fact]
    public void Structural_fragment_does_not_trigger_NULL005_unused_diagnostic()
    {
        // orderBy は通常 @placeholder では出現しないので、 IsStructuralFragment 扱いなら
        // NULL005 (param unused) を出してはならない
        var (m, c) = Compile("public void M(string orderBy) {}");
        var sql = "SELECT * FROM users ORDER BY {@orderBy}";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.DoesNotContain(result.Diagnostics.ToArray(), d => d.Descriptor.Id == "NULL005");
    }

    [Fact]
    public void Structural_fragment_does_not_trigger_NULL004_or_NULL005_when_only_structural()
    {
        // 1 つの structural placeholder + matching 引数のみのケース。
        // NULL004 (placeholder unmatched) も NULL005 (param unused) も発生してはいけない。
        var (m, c) = Compile("public void M(string orderBy) {}");
        var sql = "SELECT * FROM users ORDER BY {@orderBy}";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Empty(result.Diagnostics.ToArray());
    }

    // ---------- Page<T> magic args (pageSize / pageIndex) ----------

    [Fact]
    public void Page_magic_pageSize_arg_is_marked_IsPageMagicArg()
    {
        var (m, c) = Compile("public void M(int pageSize, int pageIndex) {}");
        var sql = "SELECT id FROM users";

        var result = ParameterBinder.Bind(m, sql, c, default, isPageReturnShape: true);

        var pageSize = result.Parameters.ToArray().Single(p => p.Name == "pageSize");
        Assert.True(pageSize.IsPageMagicArg);
    }

    [Fact]
    public void Page_magic_pageIndex_and_snake_case_variants_are_marked_IsPageMagicArg()
    {
        var (m, c) = Compile("public void M(int pageIndex, int page_size, int page_index) {}");

        var result = ParameterBinder.Bind(m, "SELECT id FROM users", c, default, isPageReturnShape: true);

        Assert.True(result.Parameters.ToArray().Single(p => p.Name == "pageIndex").IsPageMagicArg);
        Assert.True(result.Parameters.ToArray().Single(p => p.Name == "page_size").IsPageMagicArg);
        Assert.True(result.Parameters.ToArray().Single(p => p.Name == "page_index").IsPageMagicArg);
    }

    [Fact]
    public void Page_magic_args_flag_is_false_when_not_page_return_shape()
    {
        // 三角測量: 同じ名前/型でも Page 戻り値でなければ false
        var (m, c) = Compile("public void M(int pageSize, int pageIndex) {}");

        var result = ParameterBinder.Bind(m, "SELECT id FROM users WHERE x = @pageSize AND y = @pageIndex", c, default);

        Assert.All(result.Parameters.ToArray(), p => Assert.False(p.IsPageMagicArg));
    }

    [Fact]
    public void Non_int_args_named_pageSize_are_not_marked_IsPageMagicArg()
    {
        // 型違い (long) は magic 扱いしない
        var (m, c) = Compile("public void M(long pageSize) {}");

        var result = ParameterBinder.Bind(m, "SELECT id FROM users", c, default, isPageReturnShape: true);

        Assert.False(result.Parameters[0].IsPageMagicArg);
    }

    [Fact]
    public void Page_magic_args_do_not_trigger_NULL005_diagnostic()
    {
        var (m, c) = Compile("public void M(int pageSize, int pageIndex) {}");
        var sql = "SELECT id FROM users";

        var result = ParameterBinder.Bind(m, sql, c, default, isPageReturnShape: true);

        Assert.DoesNotContain(result.Diagnostics.ToArray(), d => d.Descriptor.Id == "NULL005");
    }

    [Fact]
    public void Page_magic_args_keep_NULL005_when_isPageReturnShape_false()
    {
        // 三角測量: isPageReturnShape=false ならば NULL005 が出る (既存挙動)
        var (m, c) = Compile("public void M(int pageSize, int pageIndex) {}");
        var sql = "SELECT id FROM users";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Equal(2, result.Diagnostics.ToArray().Count(d => d.Descriptor.Id == "NULL005"));
    }

    // ---------- v3.4 PR#23 Bug 2: PostgreSql / Oracle ":" prefix placeholder false-positive ----------

    [Fact]
    public void Colon_prefix_placeholder_matches_scalar_param_and_does_not_emit_NULL005()
    {
        // PostgreSql / Oracle 慣習の `:email` prefix SQL でも、 email 引数を unused 扱いしてはいけない
        var (m, c) = Compile("public void M(string email) {}");
        var sql = "SELECT id FROM users WHERE email = :email";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.Scalar, result.Parameters[0].Kind);
        Assert.DoesNotContain(result.Diagnostics.ToArray(), d => d.Descriptor.Id == "NULL005");
        Assert.DoesNotContain(result.Diagnostics.ToArray(), d => d.Descriptor.Id == "NULL004");
    }

    [Fact]
    public void Colon_prefix_in_clause_collection_does_not_emit_NULL010()
    {
        // IN (:ids) も IN (@ids) 同様に InClauseCollection と判定したい
        var (m, c) = Compile("public void M(IEnumerable<int> ids) {}");
        var sql = "SELECT * FROM t WHERE id IN (:ids)";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.InClauseCollection, result.Parameters[0].Kind);
        Assert.DoesNotContain(result.Diagnostics.ToArray(), d => d.Descriptor.Id == "NULL010");
    }

    [Fact]
    public void Postgres_cast_double_colon_does_not_consume_following_param_as_placeholder()
    {
        // SELECT id::text FROM ... WHERE id = :id : `::text` は cast、 `:id` のみが placeholder
        var (m, c) = Compile("public void M(int id) {}");
        var sql = "SELECT id::text AS s FROM t WHERE id = :id";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Single(result.Parameters);
        Assert.DoesNotContain(result.Diagnostics.ToArray(), d => d.Descriptor.Id == "NULL005");
        Assert.DoesNotContain(result.Diagnostics.ToArray(), d => d.Descriptor.Id == "NULL004");
    }
}
