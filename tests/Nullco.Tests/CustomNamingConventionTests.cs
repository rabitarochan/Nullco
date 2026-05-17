using Microsoft.CodeAnalysis;

namespace Nullco.Tests;

/// <summary>
/// v3.2 PR#13: Custom NamingConvention (<c>MSBuild "Custom:Ns.Type"</c>) の
/// ReadBuildOptions / Generator emit 動作テスト。
/// </summary>
public class CustomNamingConventionTests : GeneratorTestBase
{
    [Fact]
    public void ReadBuildOptions_parses_Custom_prefix_into_CustomNamingConventionTypeName()
    {
        var provider = new SimpleProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        });

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        Assert.True(options.IsCustomNamingConvention);
        Assert.Equal("Sample.KebabCase", options.CustomNamingConventionTypeName);
        // built-in は SnakeCase fallback
        Assert.Equal("snake_case", options.NamingConvention);
    }

    [Fact]
    public void ReadBuildOptions_returns_no_custom_for_builtin_convention()
    {
        var provider = new SimpleProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoNamingConvention"] = "PascalCase",
        });

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        Assert.False(options.IsCustomNamingConvention);
        Assert.Null(options.CustomNamingConventionTypeName);
        Assert.Equal("PascalCase", options.NamingConvention);
    }

    [Fact]
    public void ReadBuildOptions_handles_Custom_with_extra_whitespace()
    {
        var provider = new SimpleProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoNamingConvention"] = "Custom:  Sample.KebabCase  ",
        });

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        Assert.True(options.IsCustomNamingConvention);
        Assert.Equal("Sample.KebabCase", options.CustomNamingConventionTypeName);
    }

    [Fact]
    public void ReadBuildOptions_empty_type_after_Custom_is_treated_as_no_custom()
    {
        var provider = new SimpleProvider(new Dictionary<string, string>
        {
            ["build_property.NullcoNamingConvention"] = "Custom:",
        });

        var options = NullcoSourceGenerator.ReadBuildOptions(provider);

        Assert.False(options.IsCustomNamingConvention);
        Assert.Null(options.CustomNamingConventionTypeName);
    }

    private const string DerivedRepositorySource = """
        using System.Data.Common;
        using System.Collections.Generic;
        using Nullco;
        using Nullco.Abstractions;

        namespace Sample;

        public class KebabCase : INullcoNamingConvention
        {
            public string Convert(string name)
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < name.Length; i++)
                {
                    var c = name[i];
                    if (i > 0 && char.IsUpper(c)) sb.Append('-');
                    sb.Append(char.ToLowerInvariant(c));
                }
                return sb.ToString();
            }
        }

        public sealed record User(int Id, string UserName);

        public partial class UserRepository
        {
            private DbConnection _connection = null!;

            public partial List<User> FindAll();
        }
        """;

    [Fact]
    public void Custom_naming_emits_runtime_naming_field_in_generated_repository()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(DerivedRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        Assert.Contains("private static readonly global::Nullco.Abstractions.INullcoNamingConvention __nullcoNaming = new global::Sample.KebabCase();", text);
        // dialect quote field
        Assert.Contains("private const string __nullcoQuoteOpen = \"[\";", text);
        Assert.Contains("private const string __nullcoQuoteClose = \"]\";", text);
    }

    [Fact]
    public void Custom_naming_derived_query_uses_runtime_convert_for_columns_and_table()
    {
        var derivedWithFilter = """
            using System.Data.Common;
            using System.Collections.Generic;
            using Nullco;
            using Nullco.Abstractions;

            namespace Sample;

            public class KebabCase : INullcoNamingConvention
            {
                public string Convert(string name) => name.ToLowerInvariant();
            }

            public sealed record User(int Id, string UserName);

            public partial class UserRepository
            {
                private DbConnection _connection = null!;

                public partial User? FindById(int id);
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "PostgreSql",
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(derivedWithFilter, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        // 派生 SQL (FindById → SELECT id, user_name FROM user WHERE id = :id) は runtime 構築。
        // column 名は runtime convert + quote (" )
        Assert.Contains("__nullcoQuoteOpen", text);
        Assert.Contains("__nullcoNaming.Convert(\"Id\")", text);
        Assert.Contains("__nullcoNaming.Convert(\"UserName\")", text);
        Assert.Contains("__nullcoNaming.Convert(\"User\")", text);
        // dialect quote は double quote
        Assert.Contains("private const string __nullcoQuoteOpen = \"\\\"\";", text);
    }

    [Fact]
    public void Custom_naming_routes_through_StringBuilder_and_uses_runtime_convert()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(DerivedRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        // StringBuilder 経路に乗っている
        Assert.Contains("var __sb = new global::System.Text.StringBuilder();", text);
        // column 名は runtime convert 経由
        Assert.Contains("__nullcoNaming.Convert(\"Id\")", text);
        Assert.Contains("__nullcoNaming.Convert(\"UserName\")", text);
        // reader.GetOrdinal も runtime convert
        Assert.Contains("reader.GetOrdinal(__nullcoNaming.Convert(\"Id\"))", text);
        Assert.Contains("reader.GetOrdinal(__nullcoNaming.Convert(\"UserName\"))", text);
    }

    [Fact]
    public void Custom_naming_postgresql_uses_double_quote()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "PostgreSql",
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(DerivedRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        Assert.Contains("private const string __nullcoQuoteOpen = \"\\\"\";", text);
        Assert.Contains("private const string __nullcoQuoteClose = \"\\\"\";", text);
    }

    [Fact]
    public void Custom_naming_sqlserver_uses_square_brackets()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "SqlServer",
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(DerivedRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        Assert.Contains("private const string __nullcoQuoteOpen = \"[\";", text);
        Assert.Contains("private const string __nullcoQuoteClose = \"]\";", text);
    }

    [Fact]
    public void Custom_naming_oracle_uses_double_quote()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Oracle",
            ["build_property.NullcoNamingConvention"] = "Custom:Sample.KebabCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(DerivedRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        Assert.Contains("private const string __nullcoQuoteOpen = \"\\\"\";", text);
        Assert.Contains("private const string __nullcoQuoteClose = \"\\\"\";", text);
    }

    [Fact]
    public void Builtin_naming_does_not_emit_runtime_naming_field()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = "snake_case",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(DerivedRepositorySource, props);

        var generated = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = generated.ToString();

        Assert.DoesNotContain("__nullcoNaming", text);
        Assert.DoesNotContain("__nullcoQuoteOpen", text);
        // 既存通り literal 列名で reader.GetOrdinal
        Assert.Contains("reader.GetOrdinal(\"id\")", text);
        Assert.Contains("reader.GetOrdinal(\"user_name\")", text);
    }

    private sealed class SimpleProvider : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider
    {
        private readonly SimpleOptions _global;

        public SimpleProvider(IReadOnlyDictionary<string, string> globals)
        {
            _global = new SimpleOptions(globals);
        }

        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GlobalOptions => _global;
        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(SyntaxTree tree) => SimpleOptions.Empty;
        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(AdditionalText textFile) => SimpleOptions.Empty;
    }

    private sealed class SimpleOptions : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions
    {
        public static readonly SimpleOptions Empty = new(new Dictionary<string, string>());
        private readonly IReadOnlyDictionary<string, string> _values;

        public SimpleOptions(IReadOnlyDictionary<string, string> values)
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
