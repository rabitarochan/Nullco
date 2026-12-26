using System.Collections.Immutable;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Nullco.Analyzers;

namespace Nullco.Tests;

public class LookupInLoopWarningTests : GeneratorTestBase
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Data.Common;
        using System.Linq;
        using System.Threading.Tasks;
        using Nullco;
        using Nullco.Abstractions;
        namespace App;
        public class Customer { public int Id { get; set; } }
        public class Order { public int Id { get; set; } public AggregateReference<Customer, int> Customer { get; set; } }
        public interface ICustomers : IAsyncCrudRepository<Customer, int>, ICrudRepository<Customer, int> { }
        public partial class Customers(DbConnection connection) : ICustomers
        {
            private readonly DbConnection _connection = connection;
        }
        public class Unrelated { public object FindById(int id) => id; }
        public static class Caller
        {
            public static async Task Run(Customers repo, ICustomers contract, Unrelated other, List<Order> orders, int[] ids, int fixedId)
            {
                await Task.Yield();
                %CODE%
            }
        }
        """;

    [Theory]
    [InlineData("foreach (var o in orders) await repo.FindByIdAsync(o.Customer.Id);")]
    [InlineData("foreach (var o in orders) contract.FindById(o.Customer.Id);")]
    [InlineData("foreach (var o in orders) { var reference = o.Customer; var id = reference.Id; if (o.Id > 0) contract.ExistsById(id); }")]
    [InlineData("for (var i = 0; i < ids.Length; i++) await contract.ExistsByIdAsync(ids[i]);")]
    [InlineData("foreach (var o in orders) { for (var retry = 0; retry < 3; retry++) repo.FindById(o.Customer.Id); }")]
    [InlineData("var tasks = orders.Select(o => repo.FindByIdAsync(o.Customer.Id)).ToList();")]
    [InlineData("var found = orders.Select(async o => { return await repo.FindByIdAsync(o.Customer.Id); }).ToList();")]
    [InlineData("orders.ForEach(o => repo.FindById(o.Customer.Id));")]
    public async Task Lookup_per_element_is_reported(string code)
        => Assert.Equal("NULL022", Assert.Single(await Analyze(code)).Id);

    [Theory]
    [InlineData("await repo.FindByIdAsync(fixedId);")]
    [InlineData("for (var retry = 0; retry < 3; retry++) await repo.FindByIdAsync(fixedId);")]
    [InlineData("while (repo.FindById(fixedId) is null) await Task.Delay(1);")]
    [InlineData("foreach (var o in orders) other.FindById(o.Id);")]
    [InlineData("foreach (var chunk in ids.Chunk(10)) repo.FindAllById(chunk);")]
    [InlineData("var loaders = new List<Func<Customer?>>(); foreach (var o in orders) loaders.Add(() => repo.FindById(o.Customer.Id));")]
    [InlineData("var map = await repo.FindReferencedAsync(orders, o => o.Customer);")]
    [InlineData("var customer = Array.ConvertAll(ids, i => i)[0]; repo.FindById(customer);")]
    public async Task Other_lookups_are_not_reported(string code)
        => Assert.Empty(await Analyze(code));

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string code)
    {
        var compilation = CSharpCompilation.Create(
            "LookupInLoopTests",
            new[] { CSharpSyntaxTree.ParseText(Source.Replace("%CODE%", code), new CSharpParseOptions(LanguageVersion.Latest)) },
            Net80.References.All.Append(MetadataReference.CreateFromFile(typeof(Nullco.Abstractions.ColumnCodec).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create(new NullcoSourceGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        Assert.Empty(output.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));
        return await output.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new LookupInLoopAnalyzer())).GetAnalyzerDiagnosticsAsync();
    }
}
