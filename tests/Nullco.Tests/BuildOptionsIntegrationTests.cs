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
