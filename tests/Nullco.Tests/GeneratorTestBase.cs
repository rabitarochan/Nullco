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
        IReadOnlyDictionary<string, string>? globalBuildProperties = null,
        IReadOnlyDictionary<string, string>? additionalFiles = null)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));

        // v3.0 H-12: Page<T> は Nullco.Abstractions アセンブリから提供されるため、
        // ユーザーソース内の `Page<T>` が型解決できるよう MetadataReference を追加する。
        var abstractionsReference = MetadataReference.CreateFromFile(
            typeof(global::Nullco.Abstractions.Page<>).Assembly.Location);
        // v3.3 PR#17 H-11: [NullcoLogger] / ILogger を user source で解決するため
        // Microsoft.Extensions.Logging.Abstractions のメタデータ参照を追加。
        var loggingReference = MetadataReference.CreateFromFile(
            typeof(global::Microsoft.Extensions.Logging.ILogger).Assembly.Location);

        var compilation = CSharpCompilation.Create(
            assemblyName: "Nullco.Tests.Dynamic",
            syntaxTrees: new[] { syntaxTree },
            references: Net80.References.All.Concat(new[] { abstractionsReference, loggingReference }),
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var generator = new NullcoSourceGenerator();
        var optionsProvider = globalBuildProperties is null
            ? (AnalyzerConfigOptionsProvider?)null
            : new TestAnalyzerConfigOptionsProvider(globalBuildProperties);

        var additionalTexts = additionalFiles is null || additionalFiles.Count == 0
            ? ImmutableArray<AdditionalText>.Empty
            : additionalFiles
                .Select(kv => (AdditionalText)new TestAdditionalText(kv.Key, kv.Value))
                .ToImmutableArray();

        GeneratorDriver driver = optionsProvider is null && additionalTexts.IsEmpty
            ? CSharpGeneratorDriver.Create(generator)
            : CSharpGeneratorDriver.Create(
                generators: new[] { generator.AsSourceGenerator() },
                additionalTexts: additionalTexts,
                parseOptions: (CSharpParseOptions)syntaxTree.Options,
                optionsProvider: optionsProvider);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updatedCompilation, out _);

        var compileDiagnostics = updatedCompilation.GetDiagnostics();
        return (driver.GetRunResult(), compileDiagnostics);
    }

    private sealed class TestAdditionalText : AdditionalText
    {
        private readonly Microsoft.CodeAnalysis.Text.SourceText _text;

        public TestAdditionalText(string path, string content)
        {
            Path = path;
            _text = Microsoft.CodeAnalysis.Text.SourceText.From(content, System.Text.Encoding.UTF8);
        }

        public override string Path { get; }

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(System.Threading.CancellationToken cancellationToken = default) => _text;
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
