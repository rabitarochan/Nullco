using System.Collections.Immutable;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Nullco.Analyzers;

namespace Nullco.Tests;

public class OrderByColumnWarningTests : GeneratorTestBase
{
    private const string Source = """
        using System.Collections.Generic;
        using System.Data.Common;
        using Nullco;
        using Nullco.Abstractions;
        namespace App;
        public record Item(int Id, string FirstName, [property: NullcoColumn("qty")] int Quantity);
        public interface IRepo { List<Item> List(string orderBy); }
        public partial class Repo(DbConnection connection) : IRepo
        {
            private readonly DbConnection _connection = connection;
            [NullcoQuery("SELECT * FROM items ORDER BY {@orderBy}")]
            public partial List<Item> List(string orderBy);
            [NullcoQuery("SELECT i.id, i.first_name, i.qty FROM items i JOIN owners o ON o.id = i.owner_id AND o.rank > 0 ORDER BY {@column} {@direction}")]
            public partial List<Item> Joined(string column, string direction);
            [NullcoQuery("SELECT i.* FROM items i JOIN owners o ON o.id = i.owner_id ORDER BY {@orderBy}")]
            public partial List<Item> Star(string orderBy);
            [NullcoQuery("SELECT id, first_name, qty FROM {@table} ORDER BY id")]
            public partial List<Item> From(string table);
        }
        public class Order
        {
            public int Id { get; set; }
            [NullcoEmbedded(Prefix = "ship_")] public Address ShipTo { get; set; } = new("");
            public List<Line> Lines { get; set; } = new();
        }
        public record Address(string City);
        public record Line(string Sku);
        public partial class Orders(DbConnection connection) : ICrudRepository<Order, int>
        {
            private readonly DbConnection _connection = connection;
            [NullcoQuery("SELECT * FROM \"order\" ORDER BY {@orderBy}")]
            public partial List<Order> List(string orderBy);
        }
        public static class Caller
        {
            private const string Known = "first_name DESC";
            public static void Run(Repo repo, IRepo contract, Orders orders, bool flag, string input) { %CALL%; }
        }
        """;

    [Theory]
    [InlineData("repo.List(\"id\")")]
    [InlineData("repo.List(\"i.id desc, FIRST_NAME ASC NULLS LAST, \\\"qty\\\", 2\")")]
    [InlineData("repo.List(Known)")]
    [InlineData("repo.List(input)")]
    [InlineData("repo.List(\"LOWER(whatever)\")")]
    [InlineData("repo.Joined(\"rank\", \"DESC\")")]
    [InlineData("repo.Star(\"anything\")")]
    [InlineData("repo.From(\"items_2026\")")]
    [InlineData("orders.List(\"ship_city, id\")")]
    public async Task Known_or_undecidable_arguments_are_silent(string call) => Assert.Empty(await AnalyzeAsync(call));

    [Theory]
    [InlineData("repo.List(\"firstname\")", "firstname")]
    [InlineData("repo.List(\"id, quantity DESC\")", "quantity")]
    [InlineData("repo.List(orderBy: flag ? \"id\" : \"nmae\")", "nmae")]
    [InlineData("repo.List(flag switch { true => \"idd\", _ => \"id\" })", "idd")]
    [InlineData("contract.List(\"nope\")", "nope")]
    [InlineData("repo.Joined(\"nope\", \"DESC\")", "nope")]
    [InlineData("orders.List(\"city\")", "city")]
    [InlineData("orders.List(\"lines\")", "lines")]
    public async Task Unknown_columns_are_warned_at_the_argument(string call, string column)
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(call));
        Assert.Equal("NULL021", diagnostic.Id);
        Assert.Contains("'" + column + "'", diagnostic.GetMessage());
        Assert.StartsWith("\"", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
    }

    [Fact]
    public void Runtime_check_is_emitted_only_with_a_logger()
    {
        var (without, _) = RunGeneratorWithDiagnostics(Source.Replace("%CALL%", ""));
        Assert.DoesNotContain(without.GeneratedTrees, t => t.ToString().Contains("WarnIfUnknown"));

        const string field = "private readonly DbConnection _connection = connection;";
        var (with, compile) = RunGeneratorWithDiagnostics(Source.Replace("%CALL%", "").Replace(field,
            field + " [NullcoLogger] private readonly Microsoft.Extensions.Logging.ILogger _logger = null!;"));
        Assert.DoesNotContain(compile, d => d.Severity >= DiagnosticSeverity.Warning);
        var calls = string.Join("\n", with.GeneratedTrees.Select(t => t.ToString())).Split("WarnIfUnknown(").Skip(1).ToArray();
        Assert.Equal(3, calls.Length);
        Assert.Contains(calls, c => c.Contains("Aggregates.ColumnNames"));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string call)
    {
        var compilation = CSharpCompilation.Create(
            "OrderBy",
            new[] { CSharpSyntaxTree.ParseText(Source.Replace("%CALL%", call), new CSharpParseOptions(LanguageVersion.Latest)) },
            Net80.References.All.Append(MetadataReference.CreateFromFile(typeof(global::Nullco.Abstractions.Page<>).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create(new NullcoSourceGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        Assert.DoesNotContain(updated.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        return await updated.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new OrderByArgumentAnalyzer())).GetAnalyzerDiagnosticsAsync();
    }
}
