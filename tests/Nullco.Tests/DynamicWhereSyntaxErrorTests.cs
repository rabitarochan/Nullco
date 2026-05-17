// v3.2 PR#15: NULL017 (動的 WHERE 構文エラー) 専用 diagnostic。
// DynamicSqlParser parse 失敗時に発火し、 NULL013 (汎用 derivation failure) とは独立した経路で報告される。

namespace Nullco.Tests;

public class DynamicWhereSyntaxErrorTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name);
        """;

    // raw string literal で {{ を含めるには $ を使わない通常 raw string にするのが楽。
    // ここではテンプレートを変数化せず string.Replace で組み立てる。
    private static string BuildSource(string sqlBody)
    {
        return """
            using System.Data.Common;
            using System.Collections.Generic;
            using Nullco;

            namespace Sample;
            public record User(int Id, string Name);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("__SQL__")]
                public partial IEnumerable<User> Search(string? name);
            }
            """.Replace("__SQL__", sqlBody);
    }

    [Fact]
    public void NULL017_emits_when_if_block_is_unclosed()
    {
        // {{/if}} 不在
        var source = BuildSource("SELECT id, name FROM users WHERE 1=1 {{if name != null}} AND name = @name");

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL017");
        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL013");
    }

    [Fact]
    public void NULL017_message_includes_method_name_and_reason()
    {
        var source = BuildSource("SELECT id, name FROM users WHERE 1=1 {{if name != null}} AND name = @name");

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var diag = driver.Diagnostics.FirstOrDefault(d => d.Id == "NULL017");
        Assert.NotNull(diag);
        var msg = diag!.GetMessage();
        Assert.Contains("Search", msg);
        Assert.Contains("not closed", msg, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NULL017_is_error_severity()
    {
        var source = BuildSource("SELECT id, name FROM users WHERE 1=1 {{if name != null}} AND name = @name");

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var diag = driver.Diagnostics.FirstOrDefault(d => d.Id == "NULL017");
        Assert.NotNull(diag);
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, diag!.Severity);
    }

    [Fact]
    public void NULL017_emits_for_invalid_operator()
    {
        // <> は v3.2 範囲外、 != のみサポート → 演算子認識失敗
        var source = BuildSource("SELECT id, name FROM users WHERE 1=1 {{if name <> null}} AND name = @name {{/if}}");

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL017");
        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL013");
    }

    [Fact]
    public void NULL017_emits_for_invalid_literal()
    {
        // 識別子でも null/true/false でも数値でも文字列でもないトークン
        var source = BuildSource("SELECT id, name FROM users WHERE 1=1 {{if name == foobar}} AND name = @name {{/if}}");

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL017");
        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL013");
    }

    [Fact]
    public void Valid_dynamic_where_does_not_emit_NULL017()
    {
        var source = BuildSource("SELECT id, name FROM users WHERE 1=1 {{if name != null}} AND name = @name {{/if}}");

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL017");
    }

    [Fact]
    public void NULL017_emits_for_NullcoQueryFile_path_too()
    {
        // ファイル経由でも同じ NULL017 が発火する
        var source = """
            using System.Data.Common;
            using System.Collections.Generic;
            using Nullco;

            namespace Sample;
            public record User(int Id, string Name);

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQueryFile("Queries/Search.sql")]
                public partial IEnumerable<User> Search(string? name);
            }
            """;
        var files = new Dictionary<string, string>
        {
            ["/proj/Queries/Search.sql"] = "SELECT id, name FROM users WHERE 1=1 {{if name != null}} AND name = @name",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, globalBuildProperties: null, additionalFiles: files);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL017");
    }
}
