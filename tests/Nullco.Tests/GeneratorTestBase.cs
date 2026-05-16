using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Nullco.Tests;

public abstract class GeneratorTestBase
{
    protected static GeneratorDriverRunResult RunGenerator(string source = "")
    {
        var (driverResult, _) = RunGeneratorWithDiagnostics(source);
        return driverResult;
    }

    protected static (GeneratorDriverRunResult Driver, IReadOnlyList<Diagnostic> CompileDiagnostics) RunGeneratorWithDiagnostics(string source)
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
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updatedCompilation, out _);

        var compileDiagnostics = updatedCompilation.GetDiagnostics();
        return (driver.GetRunResult(), compileDiagnostics);
    }
}
