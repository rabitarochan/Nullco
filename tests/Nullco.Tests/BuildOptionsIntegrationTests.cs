using Microsoft.CodeAnalysis;

namespace Nullco.Tests;

public class BuildOptionsIntegrationTests : GeneratorTestBase
{
    private const string SimpleRepositorySource = """
        using System.Data.Common;
        using Nullco;

        namespace Sample;

        public partial class FakeRepository
        {
            private DbConnection _connection = null!;

            [NullcoQuery("SELECT 1")]
            public partial int GetOne();
        }
        """;

    [Fact]
    public void Unknown_dialect_via_MSBuild_property_reports_NULL011()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Imaginary",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(SimpleRepositorySource, props);

        Assert.Contains(driver.Diagnostics, d =>
            d.Id == "NULL011" && d.GetMessage().Contains("Imaginary"));
    }

    [Fact]
    public void Known_dialect_via_MSBuild_property_does_not_report_NULL011_and_generates_source()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(SimpleRepositorySource, props);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL011");
        Assert.Contains(driver.GeneratedTrees, t => t.FilePath.EndsWith("Sample.FakeRepository.g.cs"));
    }

    [Fact]
    public void NullcoDialect_attribute_on_class_overrides_MSBuild_property()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            [NullcoDialect("BogusDialect")]
            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQuery("SELECT 1")]
                public partial int GetOne();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props);

        Assert.Contains(driver.Diagnostics, d =>
            d.Id == "NULL011" && d.GetMessage().Contains("BogusDialect"));
    }

    [Fact]
    public void NamingConvention_MSBuild_property_is_readable_via_ReadBuildOptions()
    {
        var provider = new InlineProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoNamingConvention"] = "snake_case",
            ["build_property.NullcoDialect"] = "PostgreSql",
        });

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        Assert.Equal("PostgreSql", options.DefaultDialect);
        Assert.Equal("snake_case", options.NamingConvention);
    }

    [Fact]
    public void ReadBuildOptions_returns_nulls_when_properties_absent()
    {
        var provider = new InlineProvider(new Dictionary<string, string>());

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        Assert.Null(options.DefaultDialect);
        Assert.Null(options.NamingConvention);
    }

    [Fact]
    public void ReadBuildOptions_reads_ConfigureAwait_true_from_MSBuild()
    {
        var provider = new InlineProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoConfigureAwait"] = "true",
        });

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        Assert.True(options.ConfigureAwait);
    }

    [Fact]
    public void ReadBuildOptions_reads_ConfigureAwait_false_from_MSBuild()
    {
        var provider = new InlineProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoConfigureAwait"] = "false",
        });

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        Assert.False(options.ConfigureAwait);
    }

    [Fact]
    public void ReadBuildOptions_unknown_ConfigureAwait_value_defaults_to_false()
    {
        var provider = new InlineProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoConfigureAwait"] = "garbage",
        });

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        // 不正値は false (= ConfigureAwait(false) を付与) 扱い
        Assert.False(options.ConfigureAwait);
    }

    // v3.3 PR#17 H-11: NullcoEmitObservability / NullcoEmitSqlInActivity の MSBuild 解析
    [Fact]
    public void ReadBuildOptions_EmitObservability_defaults_to_true_when_absent()
    {
        var provider = new InlineProvider(new Dictionary<string, string>());
        var options = NullcoSourceGenerator.ReadBuildOptions(provider);
        Assert.True(options.EmitObservability);
    }

    [Fact]
    public void ReadBuildOptions_reads_EmitObservability_false()
    {
        var provider = new InlineProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoEmitObservability"] = "false",
        });
        var options = NullcoSourceGenerator.ReadBuildOptions(provider);
        Assert.False(options.EmitObservability);
    }

    [Fact]
    public void ReadBuildOptions_EmitSqlInActivity_defaults_to_true_when_absent()
    {
        var provider = new InlineProvider(new Dictionary<string, string>());
        var options = NullcoSourceGenerator.ReadBuildOptions(provider);
        Assert.True(options.EmitSqlInActivity);
    }

    [Fact]
    public void ReadBuildOptions_reads_EmitSqlInActivity_false()
    {
        var provider = new InlineProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoEmitSqlInActivity"] = "false",
        });
        var options = NullcoSourceGenerator.ReadBuildOptions(provider);
        Assert.False(options.EmitSqlInActivity);
    }

    [Fact]
    public void NullcoEmitObservability_false_MSBuild_omits_activity_emit_in_generated_source()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoEmitObservability"] = "false",
        };
        var (driver, _) = RunGeneratorWithDiagnostics(AsyncRepositorySource, props);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.DoesNotContain("NullcoActivity", text);
        Assert.DoesNotContain("NullcoMetrics", text);
        Assert.DoesNotContain("StartActivity", text);
    }

    [Fact]
    public void NullcoEmitSqlInActivity_false_MSBuild_omits_db_statement_tag()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoEmitSqlInActivity"] = "false",
        };
        var (driver, _) = RunGeneratorWithDiagnostics(AsyncRepositorySource, props);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.DoesNotContain("SetTag(\"db.statement\"", text);
        // 他の Activity tag (db.system / db.operation 等) は残る
        Assert.Contains("SetTag(\"db.system\"", text);
        Assert.Contains("SetTag(\"nullco.method\"", text);
    }

    private const string AsyncRepositorySource = """
        using System.Data.Common;
        using System.Threading;
        using System.Threading.Tasks;
        using System.Collections.Generic;
        using Nullco;

        namespace Sample;

        public class User
        {
            public int Id { get; init; }
            public string Name { get; init; } = "";
        }

        public partial class UserRepository
        {
            private DbConnection _connection = null!;

            [NullcoQuery("SELECT id, name FROM users")]
            public partial Task<List<User>> AllAsync(CancellationToken ct);
        }
        """;

    [Fact]
    public void Default_MSBuild_emits_ConfigureAwait_false_in_generated_source()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(AsyncRepositorySource, props);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains(".ConfigureAwait(false)", text);
    }

    [Fact]
    public void NullcoConfigureAwait_true_MSBuild_omits_ConfigureAwait_in_generated_source()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoConfigureAwait"] = "true",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(AsyncRepositorySource, props);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.DoesNotContain(".ConfigureAwait(false)", text);
        // ただし await 自体は残る
        Assert.Contains("await _connection.OpenAsync(ct);", text);
        Assert.Contains("await using var reader = await cmd.ExecuteReaderAsync(ct);", text);
    }

    private const string RepositoryWithEntitySource = """
        using System.Data.Common;
        using System.Collections.Generic;
        using Nullco;

        namespace Sample;

        public class User
        {
            public int Id { get; init; }
            public string UserName { get; init; } = "";
            public System.DateTime CreatedAt { get; init; }
        }

        public partial class UserRepository
        {
            private DbConnection _connection = null!;

            [NullcoQuery("SELECT id, user_name, created_at FROM users")]
            public partial IEnumerable<User> All();
        }
        """;

    [Theory]
    [InlineData("snake_case", "user_name")]
    [InlineData("preserve", "UserName")]
    [InlineData("camelCase", "userName")]
    [InlineData("PascalCase", "UserName")]
    [InlineData("UPPER_SNAKE_CASE", "USER_NAME")]
    public void NamingConvention_MSBuild_property_drives_column_name_used_in_GetOrdinal(string convention, string expectedColumn)
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = convention,
        };

        var (driver, _) = RunGeneratorWithDiagnostics(RepositoryWithEntitySource, props);

        var generated = driver.GeneratedTrees
            .FirstOrDefault(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        Assert.NotNull(generated);
        var text = generated!.ToString();

        // GetOrdinal(\"<column>\") の文字列が convention に従って生成されていることを確認
        Assert.Contains("GetOrdinal(\"" + expectedColumn + "\")", text);
    }

    [Fact]
    public void Unknown_naming_convention_value_falls_back_to_snake_case()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = "kebab-case",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(RepositoryWithEntitySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        // 未知の規約は default = snake_case にフォールバック
        Assert.Contains("GetOrdinal(\"user_name\")", text);
    }

    [Fact]
    public void NullcoColumn_attribute_overrides_naming_convention()
    {
        // [NullcoColumn("custom")] は MSBuild プロパティでの規約より優先される
        var source = """
            using System.Data.Common;
            using System.Collections.Generic;
            using Nullco;

            namespace Sample;

            public class User
            {
                public int Id { get; init; }
                [NullcoColumn("login_name")]
                public string UserName { get; init; } = "";
            }

            public partial class UserRepository
            {
                private DbConnection _connection = null!;

                [NullcoQuery("SELECT id, login_name FROM users")]
                public partial IEnumerable<User> All();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = "PascalCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        // [NullcoColumn] で指定した名前が PascalCase より優先される
        Assert.Contains("GetOrdinal(\"login_name\")", text);
        // PascalCase の変換結果である "UserName" が GetOrdinal で使われていないことを確認
        Assert.DoesNotContain("GetOrdinal(\"UserName\")", text);
    }

    private sealed class InlineProvider : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider
    {
        private readonly InlineOptions _global;

        public InlineProvider(IReadOnlyDictionary<string, string> globals)
        {
            _global = new InlineOptions(globals);
        }

        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GlobalOptions => _global;
        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(SyntaxTree tree) => InlineOptions.Empty;
        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(AdditionalText textFile) => InlineOptions.Empty;
    }

    private sealed class InlineOptions : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions
    {
        public static readonly InlineOptions Empty = new(new Dictionary<string, string>());
        private readonly IReadOnlyDictionary<string, string> _values;

        public InlineOptions(IReadOnlyDictionary<string, string> values)
        {
            _values = values;
        }

        public override bool TryGetValue(string key, out string value)
        {
            if (_values.TryGetValue(key, out var v))
            {
                value = v;
                return true;
            }
            value = string.Empty;
            return false;
        }
    }
}
