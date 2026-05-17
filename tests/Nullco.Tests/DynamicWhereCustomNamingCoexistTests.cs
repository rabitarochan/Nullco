namespace Nullco.Tests;

/// <summary>
/// v3.2 PR#13 Part D: 動的 WHERE + Custom NamingConvention の共存テスト。
/// 両機能が同時に有効でも generator が正しく runtime SQL 構築コードを emit することを確認する。
/// </summary>
public class DynamicWhereCustomNamingCoexistTests : GeneratorTestBase
{
    private const string SourceWithBothFeatures = """
        using System.Data.Common;
        using System.Collections.Generic;
        using Nullco;
        using Nullco.Abstractions;

        namespace Sample;

        public class KebabCase : INullcoNamingConvention
        {
            public string Convert(string name) => name.ToLowerInvariant();
        }

        public sealed record User(int Id, string UserName, string? Status);

        public partial class UserRepository
        {
            private DbConnection _connection = null!;

            // 動的 WHERE + Custom NamingConvention の同時利用 (inline SQL)
            [NullcoQuery(@"SELECT id, user_name, status FROM users WHERE 1=1
                {{if userName != null}} AND user_name = @userName {{/if}}
                {{if status != null}} AND status = @status {{/if}}")]
            public partial List<User> Search(string? userName, string? status);
        }
        """;

    [Fact]
    public void Both_features_active_emit_includes_StringBuilder_and_custom_naming_field()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(SourceWithBothFeatures, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        // Custom NamingConvention field
        Assert.Contains("__nullcoNaming = new global::Sample.KebabCase()", text);
        // StringBuilder 経路
        Assert.Contains("var __sb = new global::System.Text.StringBuilder();", text);
        // Dynamic WHERE if 文
        Assert.Contains("if (userName != null)", text);
        Assert.Contains("if (status != null)", text);
        // Parameter binding が条件 gate される
        Assert.Contains("pUserName.ParameterName = \"@userName\";", text);
        Assert.Contains("pStatus.ParameterName = \"@status\";", text);
        // reader.GetOrdinal は runtime convert 経由 (Custom NamingConvention)
        Assert.Contains("reader.GetOrdinal(__nullcoNaming.Convert(\"Id\"))", text);
        Assert.Contains("reader.GetOrdinal(__nullcoNaming.Convert(\"UserName\"))", text);
    }

    [Fact]
    public void Both_features_active_does_not_set_CommandText_to_literal_string()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(SourceWithBothFeatures, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        Assert.Contains("cmd.CommandText = __sb.ToString();", text);
        // 元 SQL を literal で代入していない
        Assert.DoesNotContain("cmd.CommandText = \"SELECT id, user_name, status FROM users WHERE 1=1", text);
    }
}
