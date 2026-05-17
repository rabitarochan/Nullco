namespace Nullco.Tests.Parsing;

public class QueryMethodCollectionTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name, string? Email);
        """;

    [Fact]
    public void Partial_SingleEntity_method_emits_repository_g_cs_file()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> FindByIdAsync(int id, System.Threading.CancellationToken ct);
            }
            """;

        var result = RunGenerator(source);

        Assert.Contains(result.GeneratedTrees, t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
    }

    [Fact]
    public void Generated_source_contains_partial_class_and_method_signature()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> FindByIdAsync(int id, System.Threading.CancellationToken ct);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("public partial class UserRepository", text);
        Assert.Contains("FindByIdAsync", text);
        Assert.Contains("SELECT id, name, email FROM users WHERE id = @id", text);
        Assert.Contains("await using var cmd = _connection.CreateCommand();", text);
        Assert.Contains("await _connection.OpenAsync(ct).ConfigureAwait(false);", text);
    }

    [Fact]
    public void Non_partial_method_with_NullcoQuery_is_not_collected()
    {
        var source = """
            using Nullco;

            namespace Sample;

            public class UserRepository
            {
                [NullcoQuery("SELECT 1")]
                public int Get() => 0;
            }
            """;

        var result = RunGenerator(source);

        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith(".g.cs")
            && !t.FilePath.EndsWith("NullcoAttributes.g.cs")
            && !t.FilePath.EndsWith("Nullco.Page.g.cs"));
    }

    [Fact]
    public void Multiple_SingleEntity_partial_methods_share_a_single_class_file()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? First(int id);

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> SecondAsync(int id, System.Threading.CancellationToken ct);
            }
            """;

        var result = RunGenerator(source);

        var generated = result.GeneratedTrees.Where(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs")).ToList();
        Assert.Single(generated);
        var text = generated[0].GetText().ToString();
        Assert.Contains("First", text);
        Assert.Contains("SecondAsync", text);
    }

    [Fact]
    public void Without_any_NullcoQuery_no_repository_file_is_emitted()
    {
        var result = RunGenerator(source: "");

        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith(".g.cs")
            && !t.FilePath.EndsWith("NullcoAttributes.g.cs")
            && !t.FilePath.EndsWith("Nullco.Page.g.cs"));
    }

    [Fact]
    public void Scalar_int_select_method_emits_ExecuteScalar_path()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT COUNT(*) FROM users")]
                public partial int Count();
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("public partial int Count()", text);
        Assert.Contains("var __result = cmd.ExecuteScalar();", text);
        Assert.Contains("(int)global::System.Convert.ChangeType(__result", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void Int_returning_non_select_sql_emits_ExecuteNonQuery_path()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("DELETE FROM users WHERE id = @id")]
                public partial int Delete(int id);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("public partial int Delete(int id)", text);
        // v3.3 PR#17 H-11: rows.affected tag emit のため 2 段化
        Assert.Contains("var __result = cmd.ExecuteNonQuery();", text);
        Assert.Contains("return __result;", text);
        Assert.DoesNotContain("ExecuteScalar", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void Task_returning_async_update_emits_ExecuteNonQueryAsync_without_return()
    {
        var source = """
            using System.Data.Common;
            using System.Threading;
            using System.Threading.Tasks;
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("UPDATE users SET name = @name WHERE id = @id")]
                public partial Task UpdateNameAsync(int id, string name, CancellationToken ct);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("public async partial global::System.Threading.Tasks.Task UpdateNameAsync(int id, string name, global::System.Threading.CancellationToken ct)", text);
        Assert.Contains("await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void Poco_parameter_is_expanded_into_property_bindings_and_compiles()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email)")]
                public partial int Insert(User user);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("public partial int Insert(global::Sample.User user)", text);
        Assert.Contains("pUser_Id.ParameterName = \"@id\";", text);
        Assert.Contains("pUser_Id.Value = user.Id;", text);
        Assert.Contains("pUser_Email.Value = (object?)user.Email ?? global::System.DBNull.Value;", text);
        // v3.3 PR#17 H-11: rows.affected tag emit のため 2 段化
        Assert.Contains("var __result = cmd.ExecuteNonQuery();", text);
        Assert.Contains("return __result;", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void Method_with_truly_unsupported_return_shape_is_skipped()
    {
        var source = """
            using System.Collections.Generic;
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT 1, 2")]
                public partial Dictionary<int, string> Get();
            }
            """;

        var result = RunGenerator(source);

        // Unknown shape は v1 で未対応 → 生成スキップ
        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
    }

    [Fact]
    public void Collection_return_emits_partial_method_and_compiles()
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users")]
                public partial List<User> All();
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("public partial global::System.Collections.Generic.List<global::Sample.User> All()", text);
        Assert.Contains("var __result = new global::System.Collections.Generic.List<global::Sample.User>();", text);
        Assert.Contains("while (reader.Read())", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void IN_clause_with_IEnumerable_param_emits_StringBuilder_and_compiles()
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id IN (@ids)")]
                public partial List<User> ByIds(IEnumerable<int> ids);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("new global::System.Text.StringBuilder()", text);
        Assert.Contains("__sb.Append(\"@ids_\").Append(i);", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void AsyncEnumerable_return_with_CancellationToken_emits_yield_and_compiles()
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Data.Common;
            using System.Threading;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users")]
                public partial IAsyncEnumerable<User> StreamAll(CancellationToken cancellationToken);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("public async partial global::System.Collections.Generic.IAsyncEnumerable<global::Sample.User> StreamAll(", text);
        Assert.Contains("yield return new global::Sample.User(", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void DbTransaction_param_emits_cmd_Transaction_assignment_and_compiles()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id, DbTransaction? tx);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("if (tx is not null) cmd.Transaction = tx;", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void Multiple_DbTransaction_emits_NULL007_diagnostic()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id, DbTransaction? a, DbTransaction? b);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL007");
    }

    // v3.3 PR#16 H-10: [NullcoUseConnection("name")] が QueryMethodModel に伝搬されることを保証する
    // → emit 段 (Part 4) で named connection 経路に分岐する基礎。
    [Fact]
    public void NullcoUseConnection_attribute_is_propagated_into_emitted_repository_using_named_member()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                [NullcoConnection("read")]
                private readonly DbConnection _read = null!;
                [NullcoConnection("write")]
                private readonly DbConnection _write = null!;

                [NullcoUseConnection("read")]
                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("public partial global::Sample.User? Find(int id)", text);
        // named connection "read" のメンバー (_read) が参照される
        Assert.Contains("_read.CreateCommand()", text);
        Assert.Contains("if (_read.State != global::System.Data.ConnectionState.Open)", text);
        // 他方の named (_write) は参照されない
        Assert.DoesNotContain("_write.CreateCommand()", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    // v3.3 PR#16 H-10: default 接続 + named 接続が共存し、 method 側 attribute なしなら default を使う。
    [Fact]
    public void Default_NullcoConnection_is_used_when_method_has_no_NullcoUseConnection()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                [NullcoConnection]
                private readonly DbConnection _primary = null!;
                [NullcoConnection("audit")]
                private readonly DbConnection _audit = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("_primary.CreateCommand()", text);
        Assert.DoesNotContain("_audit.CreateCommand()", text);

        var errors = diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS")).ToList();
        Assert.True(errors.Count == 0, "CS errors: " + string.Join(" | ", errors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    // v3.3 PR#16 H-10: named 接続のみで default が無く、 method 側 attribute も無い → NULL003 で error。
    [Fact]
    public void Method_without_UseConnection_when_no_default_connection_emits_NULL003()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                [NullcoConnection("read")]
                private readonly DbConnection _read = null!;
                [NullcoConnection("write")]
                private readonly DbConnection _write = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL003");
        // 該当 Repository は生成スキップ (or 当該 method スキップ) → Find のシグネチャが含まれないこと
        var tree = driver.GeneratedTrees.SingleOrDefault(t => t.FilePath.EndsWith("UserRepository.g.cs"));
        if (tree is not null)
        {
            var text = tree.GetText().ToString();
            Assert.DoesNotContain("public partial global::Sample.User? Find(int id)", text);
        }
    }

    // v3.3 PR#16 H-10: [NullcoUseConnection("unknown")] が指定されたが該当 named が存在しない → NULL003。
    [Fact]
    public void Method_with_UseConnection_pointing_unknown_name_emits_NULL003()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                [NullcoConnection]
                private readonly DbConnection _primary = null!;

                [NullcoUseConnection("unknown")]
                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL003");
    }

    [Fact]
    public void Generated_source_compiles_without_CS_errors()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> FindByIdAsync(int id, System.Threading.CancellationToken ct);

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? FindById(int id);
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
