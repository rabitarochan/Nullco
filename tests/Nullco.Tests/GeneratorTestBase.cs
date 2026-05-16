using System.Collections.Immutable;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nullco.Tests;

public abstract class GeneratorTestBase
{
    protected static GeneratorDriverRunResult RunGenerator(string source = "")
    {
        var (driverResult, _) = RunGeneratorWithDiagnostics(source);
        return driverResult;
    }

    protected static (GeneratorDriverRunResult Driver, IReadOnlyList<Diagnostic> CompileDiagnostics) RunGeneratorWithDiagnostics(
        string source,
        IReadOnlyDictionary<string, string>? globalBuildProperties = null)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));

        var compilation = CSharpCompilation.Create(
            assemblyName: "Nullco.Tests.Dynamic",
            syntaxTrees: new[] { syntaxTree },
            references: Net80.References.All,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var generator = new NullcoSourceGenerator();
        var optionsProvider = globalBuildProperties is null
            ? (AnalyzerConfigOptionsProvider?)null
            : new TestAnalyzerConfigOptionsProvider(globalBuildProperties);

        GeneratorDriver driver = optionsProvider is null
            ? CSharpGeneratorDriver.Create(generator)
            : CSharpGeneratorDriver.Create(
                generators: new[] { generator.AsSourceGenerator() },
                additionalTexts: ImmutableArray<AdditionalText>.Empty,
                parseOptions: (CSharpParseOptions)syntaxTree.Options,
                optionsProvider: optionsProvider);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updatedCompilation, out _);

        var compileDiagnostics = updatedCompilation.GetDiagnostics();
        return (driver.GetRunResult(), compileDiagnostics);
    }

    private sealed class TestAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly TestAnalyzerConfigOptions _global;

        public TestAnalyzerConfigOptionsProvider(IReadOnlyDictionary<string, string> globals)
        {
            _global = new TestAnalyzerConfigOptions(globals);
        }

        public override AnalyzerConfigOptions GlobalOptions => _global;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => TestAnalyzerConfigOptions.Empty;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => TestAnalyzerConfigOptions.Empty;
    }

    private sealed class TestAnalyzerConfigOptions : AnalyzerConfigOptions
    {
        public static readonly TestAnalyzerConfigOptions Empty = new(new Dictionary<string, string>());
        private readonly IReadOnlyDictionary<string, string> _values;

        public TestAnalyzerConfigOptions(IReadOnlyDictionary<string, string> values)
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
