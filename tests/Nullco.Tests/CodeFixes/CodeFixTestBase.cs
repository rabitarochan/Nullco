using System.Collections.Immutable;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Nullco.Tests.CodeFixes;

/// <summary>
/// CodeFix を直接 Roslyn API で駆動するテスト基盤。
/// VerifyCS.VerifyCodeFixAsync は DiagnosticAnalyzer を要求するが、 Nullco は
/// IIncrementalGenerator 経由で diagnostic を発火するため、 generator を実行して
/// 得た diagnostic を CodeFixProvider に渡す形でテストする。
/// </summary>
internal static class CodeFixTestBase
{
    /// <summary>
    /// source を generator で解析して expectedId に一致する diagnostic を取得し、
    /// codeFix を適用した結果のソースを返す。
    /// </summary>
    public static async Task<string> ApplyCodeFixAsync(
        string source,
        string expectedDiagnosticId,
        CodeFixProvider codeFix,
        int expectedDiagnosticCount = 1)
    {
        var diagnostics = RunGeneratorAndCollectDiagnostics(source, out var workspace, out var document);
        var matching = diagnostics.Where(d => d.Id == expectedDiagnosticId).ToImmutableArray();
        Assert.Equal(expectedDiagnosticCount, matching.Length);

        var allFixedSource = source;
        foreach (var diagnostic in matching)
        {
            var actions = new List<CodeAction>();
            var context = new CodeFixContext(
                document,
                diagnostic,
                registerCodeFix: (action, _) => actions.Add(action),
                cancellationToken: CancellationToken.None);

            await codeFix.RegisterCodeFixesAsync(context);

            Assert.NotEmpty(actions);

            var operations = await actions[0].GetOperationsAsync(CancellationToken.None);
            var applyOp = operations.OfType<ApplyChangesOperation>().Single();
            var changedSolution = applyOp.ChangedSolution;
            document = changedSolution.GetDocument(document.Id)!;
        }

        var finalText = await document.GetTextAsync();
        workspace.Dispose();
        return finalText.ToString();
    }

    /// <summary>
    /// codeFix を適用しようと試みた結果、 CodeAction が登録されなかったことを確認する。
    /// (例えば該当 diagnostic が存在しない、 既に partial 付きで対象 syntax が無い等)
    /// </summary>
    public static async Task<int> CountRegisteredActionsAsync(
        string source,
        string expectedDiagnosticId,
        CodeFixProvider codeFix)
    {
        var diagnostics = RunGeneratorAndCollectDiagnostics(source, out var workspace, out var document);
        var matching = diagnostics.Where(d => d.Id == expectedDiagnosticId).ToImmutableArray();

        var total = 0;
        foreach (var diagnostic in matching)
        {
            var actions = new List<CodeAction>();
            var context = new CodeFixContext(
                document,
                diagnostic,
                registerCodeFix: (action, _) => actions.Add(action),
                cancellationToken: CancellationToken.None);

            await codeFix.RegisterCodeFixesAsync(context);
            total += actions.Count;
        }

        workspace.Dispose();
        return total;
    }

    private static ImmutableArray<Diagnostic> RunGeneratorAndCollectDiagnostics(
        string source,
        out AdhocWorkspace workspace,
        out Document document)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var abstractionsReference = MetadataReference.CreateFromFile(
            typeof(global::Nullco.Abstractions.Page<>).Assembly.Location);
        var loggingReference = MetadataReference.CreateFromFile(
            typeof(global::Microsoft.Extensions.Logging.ILogger).Assembly.Location);

        var references = Net80.References.All.Concat(new[] { abstractionsReference, loggingReference }).ToArray();
        var compilation = CSharpCompilation.Create(
            assemblyName: "Nullco.CodeFix.Tests.Dynamic",
            syntaxTrees: new[] { syntaxTree },
            references: references,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var generator = new NullcoSourceGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _);
        var runResult = driver.GetRunResult();

        // AdhocWorkspace に同じソースを Document として配置 (CodeFix が編集する対象)
        workspace = new AdhocWorkspace();
        var projectInfo = ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Create(),
            name: "Nullco.CodeFix.Tests.Dynamic",
            assemblyName: "Nullco.CodeFix.Tests.Dynamic",
            language: LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest),
            metadataReferences: references);
        var project = workspace.AddProject(projectInfo);
        document = workspace.AddDocument(project.Id, "Source.cs", SourceText.From(source));

        return runResult.Diagnostics;
    }
}
