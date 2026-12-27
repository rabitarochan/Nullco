using System.Collections.Immutable;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Nullco.Tests;

/// <summary>generator が報告する警告を、 #pragma warning と .editorconfig で抑制できることを確認する。</summary>
public class DiagnosticSuppressionTests
{
    private const string RepositoryPath = "/src/Repository.cs";

    private const string Prelude = """
        using System.Data.Common;
        using Nullco;
        using Nullco.Abstractions;
        namespace App;
        public record User(int Id, string Name);

        """;

    private const string UnusedParameter = """
        public partial class UserRepository
        {
            private readonly DbConnection _connection = null!;
            [NullcoQuery("SELECT id, name FROM users WHERE id = @id")]
            public partial User? Find(int id, int unused);
        }
        """;

    private const string UnknownProperty = """
        public partial class UserRepository
        {
            private readonly DbConnection _connection = null!;
            public partial User? FindByMissing(string missing);
        }
        """;

    private const string OutputWithoutAttribute = """
        public partial class UserRepository
        {
            private readonly DbConnection _connection = null!;
            [NullcoStoredProcedure("sp_count_users")]
            public partial int CountUsers(DbParameter total);
        }
        """;

    private const string UnwritableProperty = """
        public class Item { public int Id { get; set; } public string Name { get; } = ""; }
        [NullcoDialect("Sqlite")]
        public partial class ItemRepository : ICrudRepository<Item, int>
        {
            private readonly DbConnection _connection = null!;
        }
        """;

    public static TheoryData<string, string> Warnings => new()
    {
        { "NLC005", UnusedParameter },
        { "NLC013", UnknownProperty },
        { "NLC018", OutputWithoutAttribute },
        { "NLC020", UnwritableProperty },
    };

    [Theory]
    [MemberData(nameof(Warnings))]
    public void Warning_points_into_the_source_file(string id, string source)
    {
        var diagnostic = Assert.Single(Run(Prelude + source), d => d.Id == id);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Equal(RepositoryPath, diagnostic.Location.SourceTree!.FilePath);
    }

    [Theory]
    [MemberData(nameof(Warnings))]
    public void Pragma_suppresses_the_warning_only_where_it_applies(string id, string source)
    {
        var disabled = $"{Prelude}\n#pragma warning disable {id}\n{source}\n#pragma warning restore {id}\n";
        Assert.DoesNotContain(Run(disabled), d => d.Id == id && !d.IsSuppressed);

        var restored = $"{Prelude}\n#pragma warning disable {id}\n#pragma warning restore {id}\n{source}";
        Assert.Contains(Run(restored), d => d.Id == id && !d.IsSuppressed);
    }

    [Theory]
    [MemberData(nameof(Warnings))]
    public void Editorconfig_changes_the_severity(string id, string source)
    {
        Assert.DoesNotContain(Run(Prelude + source, new Severities(RepositoryPath, id, ReportDiagnostic.Suppress)), d => d.Id == id);
        Assert.Contains(Run(Prelude + source, new Severities("/src/Other.cs", id, ReportDiagnostic.Suppress)), d => d.Id == id);

        var error = Assert.Single(Run(Prelude + source, new Severities(RepositoryPath, id, ReportDiagnostic.Error)), d => d.Id == id);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
    }

    [Fact]
    public void Warning_follows_edits_when_the_driver_is_reused()
    {
        var compilation = Compile(Prelude + UnusedParameter, null);
        var driver = Driver().RunGenerators(compilation);
        var before = Assert.Single(driver.GetRunResult().Diagnostics);

        // 別のファイルだけの変更では、 新しい compilation の構文木を指したまま報告が続く
        compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Unrelated { }", ParseOptions, "/src/Unrelated.cs"));
        driver = driver.RunGenerators(compilation);
        Assert.Equal(before.Location, Assert.Single(driver.GetRunResult().Diagnostics).Location);

        var tree = compilation.SyntaxTrees.Single(t => t.FilePath == RepositoryPath);
        var edited = CSharpSyntaxTree.ParseText("// one more line\n" + Prelude + UnusedParameter, ParseOptions, RepositoryPath);
        compilation = compilation.ReplaceSyntaxTree(tree, edited);
        driver = driver.RunGenerators(compilation);
        var after = Assert.Single(driver.GetRunResult().Diagnostics);
        Assert.Same(edited, after.Location.SourceTree);
        Assert.Equal(before.Location.GetLineSpan().StartLinePosition.Line + 1, after.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public void Unrelated_edit_does_not_regenerate_the_repository()
    {
        var compilation = Compile(Prelude + UnusedParameter, null);
        var driver = Driver(trackSteps: true).RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Unrelated { }", ParseOptions, "/src/Unrelated.cs")));

        // 診断の報告だけが実行し直され、 コードの出力は前回の結果を使う
        var reasons = driver.GetRunResult().Results.Single().TrackedOutputSteps.Values
            .SelectMany(steps => steps).SelectMany(step => step.Outputs).Select(output => output.Reason).ToArray();
        Assert.Single(reasons, reason => reason != IncrementalStepRunReason.Cached);
        Assert.Contains(IncrementalStepRunReason.Cached, reasons);
    }

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);

    private static ImmutableArray<Diagnostic> Run(string source, SyntaxTreeOptionsProvider? severities = null)
    {
        Driver().RunGeneratorsAndUpdateCompilation(Compile(source, severities), out _, out var diagnostics);
        return diagnostics;
    }

    private static GeneratorDriver Driver(bool trackSteps = false) => CSharpGeneratorDriver.Create(
        new[] { new NullcoSourceGenerator().AsSourceGenerator() },
        parseOptions: ParseOptions,
        driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackSteps));

    private static CSharpCompilation Compile(string source, SyntaxTreeOptionsProvider? severities) => CSharpCompilation.Create(
        "Nullco.Tests.Suppression",
        new[] { CSharpSyntaxTree.ParseText(source, ParseOptions, RepositoryPath) },
        Net80.References.All.Append(MetadataReference.CreateFromFile(typeof(global::Nullco.Abstractions.Page<>).Assembly.Location)),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)
            .WithSyntaxTreeOptionsProvider(severities));

    /// <summary>.editorconfig の dotnet_diagnostic.ID.severity と同じく、 ファイルごとに重大度を返す。</summary>
    private sealed class Severities(string path, string id, ReportDiagnostic severity) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic result)
        {
            result = severity;
            return tree.FilePath == path && diagnosticId == id;
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic result)
        {
            result = ReportDiagnostic.Default;
            return false;
        }
    }
}
