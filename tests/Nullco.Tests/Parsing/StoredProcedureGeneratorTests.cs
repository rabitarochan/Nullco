// v3.2 PR#14: [NullcoStoredProcedure] / [NullcoOutput] の generator pipeline integration テスト。
// MethodEmitter 単体テスト (MethodEmitterTests.Sp_*) と異なり、 ここでは pipeline 全体を通して
// 生成された .g.cs が正しく compile し、 期待 emit を含むことを検証する。

namespace Nullco.Tests.Parsing;

public class StoredProcedureGeneratorTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name, string? Email);
        """;
    private const string OrderPoco = """
        namespace Sample;
        public record Order(int Id, decimal Total);
        """;

    [Fact]
    public void Sp_SingleEntity_emits_CommandType_StoredProcedure_and_sp_name()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_get_user")]
                public partial Task<User?> GetUserAsync(int id, System.Threading.CancellationToken ct);
            }
            """;

        var (driver, diags) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("cmd.CommandText = \"sp_get_user\";", text);
        Assert.Contains("cmd.CommandType = global::System.Data.CommandType.StoredProcedure;", text);
        Assert.Contains("GetUserAsync", text);
    }

    [Fact]
    public void Sp_int_NonQuery_emits_ExecuteNonQuery()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_insert_user")]
                public partial int InsertUser(string name);
            }
            """;

        var (driver, diags) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("cmd.CommandText = \"sp_insert_user\";", text);
        Assert.Contains("cmd.CommandType = global::System.Data.CommandType.StoredProcedure;", text);
        // v3.3 PR#17 H-11: rows.affected tag emit のため 2 段化
        Assert.Contains("var __result = cmd.ExecuteNonQuery();", text);
        Assert.Contains("return __result;", text);
    }

    [Fact]
    public void Sp_with_NullcoOutput_DbParameter_emits_SafeAdd_call()
    {
        // v3.4 hotfix: provider 固有 DbParameter (SqlParameter 等) は内部 Parent ref を持つため、
        // 同じ instance を複数 command で使い回すと「既に別 collection に属する」例外を投げる。
        // generator は cmd.Parameters.Add(p) ではなく NullcoDbParameter.SafeAdd(cmd, p) 経由で emit する。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_count_users")]
                public partial int CountUsers([NullcoOutput] DbParameter totalOut);
            }
            """;

        var (driver, diags) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        // v3.4 hotfix: SafeAdd 経由 emit
        Assert.Contains("global::Nullco.Abstractions.NullcoDbParameter.SafeAdd(cmd, totalOut);", text);
        // raw な cmd.Parameters.Add(totalOut) は emit されない
        Assert.DoesNotContain("cmd.Parameters.Add(totalOut);", text);
        // ParameterName / Value は emit されない (caller 責務)
        Assert.DoesNotContain("totalOut.ParameterName", text);
        Assert.DoesNotContain("totalOut.Value", text);
    }

    [Fact]
    public void Sp_with_IN_scalar_and_OUT_DbParameter_emits_both_bindings()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_get_by_id")]
                public partial User? GetById(int id, [NullcoOutput] DbParameter totalOut);
            }
            """;

        var (driver, diags) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        // IN scalar は通常の binding
        Assert.Contains("pId.ParameterName = \"@id\";", text);
        // v3.4 hotfix: OUT は SafeAdd 経由
        Assert.Contains("global::Nullco.Abstractions.NullcoDbParameter.SafeAdd(cmd, totalOut);", text);
        // signature
        Assert.Contains("global::System.Data.Common.DbParameter totalOut", text);
    }

    [Fact]
    public void Sp_two_result_set_tuple_emits_NextResult_path_and_compiles()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Collections.Generic;
            using Nullco;

            namespace Sample;
            public record User(int Id, string Name, string? Email);
            public record Order(int Id, decimal Total);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_get_user_and_orders")]
                public partial (IReadOnlyList<User>, IReadOnlyList<Order>) GetUserAndOrders(int id);
            }
            """;

        var (driver, diags) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("cmd.CommandText = \"sp_get_user_and_orders\";", text);
        Assert.Contains("cmd.CommandType = global::System.Data.CommandType.StoredProcedure;", text);
        Assert.Contains("var __r0 = new global::System.Collections.Generic.List<global::Sample.User>", text);
        Assert.Contains("var __r1 = new global::System.Collections.Generic.List<global::Sample.Order>", text);
        Assert.Contains("reader.NextResult();", text);
        Assert.Contains("return (__r0, __r1);", text);
    }

    [Fact]
    public void Sp_async_two_result_set_tuple_emits_NextResultAsync_and_compiles()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Nullco;

            namespace Sample;
            public record User(int Id, string Name, string? Email);
            public record Order(int Id, decimal Total);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_get_user_and_orders")]
                public partial Task<(IReadOnlyList<User>, IReadOnlyList<Order>)> GetUserAndOrdersAsync(int id, System.Threading.CancellationToken ct);
            }
            """;

        var (driver, diags) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("cmd.CommandType = global::System.Data.CommandType.StoredProcedure;", text);
        Assert.Contains("await reader.NextResultAsync(ct).ConfigureAwait(false);", text);
        Assert.Contains("return (__r0, __r1);", text);
    }

    [Fact]
    public void Sp_three_tuple_emits_two_NextResults_and_compiles()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Collections.Generic;
            using Nullco;

            namespace Sample;
            public record User(int Id, string Name, string? Email);
            public record Order(int Id, decimal Total);
            public record Tag(int Id, string Label);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_get_multi")]
                public partial (IReadOnlyList<User>, IReadOnlyList<Order>, IReadOnlyList<Tag>) GetMulti();
            }
            """;

        var (driver, diags) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("var __r0 = new global::System.Collections.Generic.List<global::Sample.User>", text);
        Assert.Contains("var __r1 = new global::System.Collections.Generic.List<global::Sample.Order>", text);
        Assert.Contains("var __r2 = new global::System.Collections.Generic.List<global::Sample.Tag>", text);
        Assert.Contains("return (__r0, __r1, __r2);", text);

        // NextResult は 2 回 (tuple 要素数 - 1)
        var first = text.IndexOf("reader.NextResult();", System.StringComparison.Ordinal);
        Assert.True(first > 0);
        var second = text.IndexOf("reader.NextResult();", first + 1, System.StringComparison.Ordinal);
        Assert.True(second > first);
        var third = text.IndexOf("reader.NextResult();", second + 1, System.StringComparison.Ordinal);
        Assert.True(third < 0);
    }

    [Fact]
    public void Sp_does_not_invoke_SqlRewriter_or_dynamic_path()
    {
        // SP 名は SQL ではないため、 IN 句展開 / 動的 WHERE / sentinel 展開 などのいかなる解析にも乗らないこと。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_with_at_signs (@whatever)")]
                public partial int Run();
            }
            """;

        var (driver, diags) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        // SP 名はそのまま CommandText に渡る (placeholder 解釈なし)
        Assert.Contains("cmd.CommandText = \"sp_with_at_signs (@whatever)\";", text);
        // 動的 SQL の StringBuilder 経路に流れていない
        Assert.DoesNotContain("var __sb = new global::System.Text.StringBuilder();", text);
    }

    [Fact]
    public void Sp_partial_method_must_be_partial_otherwise_NULL001()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_x")]
                public User? Get(int id) => null;
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);
        var generatorDiagnostics = driver.Results.SelectMany(r => r.Diagnostics).ToList();

        Assert.Contains(generatorDiagnostics, d => d.Id == "NULL001");
    }
}
