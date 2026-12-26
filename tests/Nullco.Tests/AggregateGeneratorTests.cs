using Microsoft.CodeAnalysis;

namespace Nullco.Tests;

public class AggregateGeneratorTests : GeneratorTestBase
{
    private const string Prelude = """
        using System;
        using System.Collections.Generic;
        using System.Data.Common;
        using System.Threading;
        using System.Threading.Tasks;
        using Nullco;
        using Nullco.Abstractions;
        namespace App;

        """;

    private static (string[] Ids, string[] Messages, string Generated) Run(string source, params (string Key, string Value)[] properties)
    {
        var (driver, compile) = RunGeneratorWithDiagnostics(
            Prelude + source,
            properties.Length == 0 ? null : properties.ToDictionary(p => "build_property." + p.Key, p => p.Value));
        var generator = driver.Diagnostics;
        var problems = generator.Concat(compile.Where(d => d.Severity >= DiagnosticSeverity.Warning)).ToArray();
        var generated = string.Join("\n", driver.GeneratedTrees
            .Where(t => t.FilePath.EndsWith(".Aggregate.g.cs", StringComparison.Ordinal))
            .Select(t => t.ToString()));
        return (problems.Select(d => d.Id).ToArray(), problems.Select(d => d.ToString()).ToArray(), generated);
    }

    private static string RunClean(string source, params (string Key, string Value)[] properties)
    {
        var (_, messages, generated) = Run(source, properties);
        Assert.Empty(messages);
        Assert.NotEmpty(generated);
        return generated;
    }

    private static string Repository(string type, string id, string body = "", string dialect = "PostgreSql", string kind = "ICrudRepository")
        => $$"""

            [NullcoDialect("{{dialect}}")]
            public partial class Repo(DbConnection connection) : {{kind}}<{{type}}, {{id}}>
            {
                private readonly DbConnection _connection = connection;
                {{body}}
            }
            """;

    [Theory]
    [InlineData("ICrudRepository")]
    [InlineData("IAsyncCrudRepository")]
    [InlineData("IPagingAndSortingRepository")]
    [InlineData("IAsyncPagingAndSortingRepository")]
    public void Implements_the_whole_contract(string kind)
        => RunClean("public class Item { public int Id { get; set; } public string Name { get; set; } = \"\"; }" + Repository("Item", "int", kind: kind));

    [Theory]
    [InlineData("public record Item(int Id, string? Name);")]
    [InlineData("public record Item { public required int Id { get; init; } public required List<Part> Parts { get; init; } } public record Part(string Code);")]
    [InlineData("public class Item { public int Id { get; set; } public required Part Part { get; set; } } public class Part { public string? Code { get; set; } }")]
    [InlineData("public class Item { public Item(int id) { Id = id; } public int Id { get; } public IList<Part> Parts { get; } = new List<Part>(); } public record Part(string Code);")]
    [InlineData("public class Item { [NullcoPersistenceConstructor] internal Item(int id, string name) { Id = id; Name = name; } public Item() { } public int Id { get; private set; } public string Name { get; private set; } = \"\"; }")]
    [InlineData("public class Item { public int Id { get; set; } [NullcoMappedCollection(IdColumn = \"list_item\")] public Part[] Parts { get; set; } = Array.Empty<Part>(); public Dictionary<int, Part> ByNumber { get; set; } = new(); } [NullcoTable(\"other\", Schema = \"s\")] public record Part(string Code);")]
    [InlineData("public class Item { public int Id { get; set; } public DateTime At { get; set; } public TimeSpan? Length { get; set; } public DayOfWeek? Day { get; set; } public char C { get; set; } public TimeOnly T { get; set; } public DateTimeOffset? O { get; set; } public int[]? Numbers { get; set; } public uint U { get; set; } public Uri? Unused => null; }")]
    [InlineData("public class Item { public int Id { get; set; } [NullcoEmbedded] public Money Price { get; set; } [NullcoEmbedded(Prefix = \"old_\")] public Money? OldPrice { get; set; } } public readonly record struct Money(decimal Amount, string Currency);")]
    [InlineData("public class Item { public int Id { get; set; } [NullcoEmbedded] public Outer? O { get; set; } } public class Outer { [NullcoEmbedded(Prefix = \"i_\")] public Inner? I { get; set; } public AggregateReference<Item, int> Parent { get; set; } } public class Inner { public int A { get; set; } }")]
    public void Generated_code_compiles_without_warnings_for_supported_shapes(string entity)
    {
        RunClean(entity + Repository("Item", "int"));
        RunClean(entity + Repository("Item", "int", dialect: "Sqlite", kind: "IAsyncCrudRepository"));
    }

    [Theory]
    [InlineData("public class Item { public string Name { get; set; } = \"\"; }", "has no ID")]
    [InlineData("public class Item { public long Id { get; set; } }", "ID type 'int'")]
    [InlineData("public class Item { [NullcoId] public int A { get; set; } [NullcoId] public int B { get; set; } }", "more than one [NullcoId]")]
    [InlineData("public class Item { public int Id { get; set; } public Item? Parent { get; set; } }", "contains itself")]
    [InlineData("public class Item { public int Id { get; set; } public object? Any { get; set; } }", "unsupported type")]
    [InlineData("public class Item { public int Id { get; set; } [NullcoVersion] public string? V { get; set; } }", "[NullcoVersion]")]
    [InlineData("public class Item { public int Id { get; set; } [NullcoCreatedDate] public int V { get; set; } }", "audit date")]
    [InlineData("public class Item { public int Id { get; set; } public IReadOnlyList<Part> Parts { get; } = new List<Part>(); } public record Part(string Code);", "needs a setter or a mutable collection")]
    [InlineData("public class Item { public int Id { get; set; } public HashSet<Part> Parts { get; set; } = new(); } public class Part { public List<Bolt> Bolts { get; set; } = new(); } public record Bolt(int Size);", "needs an ID")]
    [InlineData("public class Item { public int Id { get; set; } public List<Part> A { get; set; } = new(); public List<Part> B { get; set; } = new(); } public record Part(string Code);", "share the same table")]
    [InlineData("public class Item { private Item(int secret) { } public int Id { get; set; } }", "no accessible constructor")]
    public void Unsupported_shapes_are_reported(string entity, string reason)
    {
        var (_, messages, _) = Run(entity + Repository("Item", "int"));
        Assert.Contains(messages, m => m.Contains("NULL019") && m.Contains(reason));
    }

    [Fact]
    public void Property_that_cannot_be_written_is_warned()
    {
        var (ids, _, generated) = Run("public class Item { public int Id { get; set; } public string Name { get; } = \"\"; }" + Repository("Item", "int"));
        Assert.Equal(new[] { "NULL020" }, ids);
        Assert.DoesNotContain("\"name\"", generated);
    }

    [Fact]
    public void Repository_must_be_partial()
    {
        var (ids, _, _) = Run("public record Item(int Id); public class Repo : ICrudRepository<Item, int> { }");
        Assert.Contains("NULL002", ids);
    }

    [Fact]
    public void Hand_written_implementations_and_subclasses_are_left_alone()
        => RunClean("""
            public record Item(int Id);
            public interface IItems : ICrudRepository<Item, int> { }
            public class Fake : IItems
            {
                public Item Save(Item entity) => entity;
                public IReadOnlyList<Item> SaveAll(IEnumerable<Item> entities) => new List<Item>(entities);
                public Item? FindById(int id) => null;
                public bool ExistsById(int id) => false;
                public IReadOnlyList<Item> FindAll() => Array.Empty<Item>();
                public IReadOnlyList<Item> FindAllById(IEnumerable<int> ids) => Array.Empty<Item>();
                public long Count() => 0;
                public void DeleteById(int id) { }
                public void Delete(Item entity) { }
                public void DeleteAllById(IEnumerable<int> ids) { }
                public void DeleteAll(IEnumerable<Item> entities) { }
                public void DeleteAll() { }
            }
            public class Derived(DbConnection connection) : Repo(connection), IDisposable { public void Dispose() { } }
            """ + Repository("Item", "int"));

    [Fact]
    public void Missing_connection_is_reported_once()
    {
        const string method = "{ [NullcoQuery(\"DELETE FROM item\")] public partial int Clear(); }";
        const string item = "public record Item(int Id); public partial class Repo";
        static int Count(string source) => Run(source).Ids.Count(id => id == "NULL003");
        Assert.Equal(1, Count(item + " : ICrudRepository<Item, int> { }"));
        Assert.Equal(Count(item + method), Count(item + " : ICrudRepository<Item, int>" + method));
    }

    [Fact]
    public void Repository_split_over_several_partial_declarations_is_generated_once()
        => RunClean("public record Item(int Id, string Name); public partial class Repo { public partial Item? FindByName(string name); }" + Repository("Item", "int"));

    [Fact]
    public void User_declared_member_replaces_the_generated_one()
        => RunClean("public record Item(int Id);" + Repository("Item", "int", "public long Count() => Aggregates.Count() + 1;"));

    [Theory]
    [InlineData("public partial Item? FindByMissing(int x);", "NULL013")]
    [InlineData("public partial Item? FindByName(int name);", "NULL013")]
    [InlineData("public partial Item? FindByName();", "NULL013")]
    [InlineData("public partial List<Item> FindByAgeIgnoreCase(int age);", "NULL013")]
    [InlineData("public partial Page<Item> FindByName(string name);", "NULL013")]
    [InlineData("public partial string CountByName(string name);", "NULL013")]
    [InlineData("public partial List<Item> FindByNameOrderByMissing(string name);", "NULL013")]
    [InlineData("public partial List<Dto> FindByName(string name); public record Dto(string Missing);", "NULL013")]
    public void Invalid_derived_methods_are_reported_without_cascading_errors(string method, string id)
    {
        var (ids, _, _) = Run("public record Item(int Id, string Name, int Age);" + Repository("Item", "int", method));
        Assert.Equal(new[] { id }, ids);
    }

    [Fact]
    public void Lock_and_distinct_are_part_of_the_query()
    {
        var generated = RunClean("public record Item(int Id, string Name);" + Repository("Item", "int",
            "[NullcoLock(NullcoLockMode.PessimisticWrite)] public partial Item? FindByName(string name); public partial Task<List<Item>> FindDistinctByNameNotNullAsync(CancellationToken ct = default);"));
        Assert.Contains("Lock = global::Nullco.Abstractions.LockMode.PessimisticWrite", generated);
        Assert.Contains("Distinct = true", generated);
    }

    [Fact]
    public void Naming_convention_applies_to_tables_columns_and_key_suffix()
    {
        const string source = "public class OrderHead { public int Id { get; set; } public string FirstName { get; set; } = \"\"; [NullcoColumn(\"x\")] public int Other { get; set; } }";
        var pascal = RunClean(source + Repository("OrderHead", "int"), ("NullcoNamingConvention", "PascalCase"));
        Assert.Contains("\"OrderHead\"", pascal);
        Assert.Contains("new(\"FirstName\"", pascal);
        Assert.Contains("new(\"x\"", pascal);
        Assert.Contains("\"Key\"", pascal);
    }

    [Fact]
    public void Custom_naming_convention_is_evaluated_at_runtime()
    {
        const string source = "public class Upper : INullcoNamingConvention { public string Convert(string name) => name.ToUpperInvariant(); } public class Item { public int Id { get; set; } [NullcoEmbedded(Prefix = \"p_\")] public Part P { get; set; } = new(1); } public record Part(int Size);";
        var generated = RunClean(source + Repository("Item", "int"), ("NullcoNamingConvention", "Custom:App.Upper"));
        Assert.Contains("\"p_\" + __nullcoNaming.Convert(\"Size\")", generated);
    }

    [Fact]
    public void Type_handler_makes_a_class_a_column()
    {
        const string source = """
            public class Email { public string Value = ""; }
            public class EmailHandler : INullcoTypeHandler<Email>
            {
                public System.Data.DbType TargetDbType => System.Data.DbType.String;
                public void Set(DbParameter parameter, Email value) => parameter.Value = value.Value;
                public Email Get(DbDataReader reader, int ordinal) => new() { Value = reader.GetString(ordinal) };
            }
            public class Item { public int Id { get; set; } public Email? Email { get; set; } }
            """;
        Assert.Contains("__nullcoHandler_App_Email.Get(r, o)", RunClean(source + Repository("Item", "int", "public partial Item? FindByEmail(Email email);")));
    }

    [Theory]
    [InlineData("PostgreSql", false)]
    [InlineData("SqlServer", false)]
    [InlineData("Oracle", false)]
    [InlineData("Sqlite", true)]
    [InlineData("MySql", true)]
    public void Sequence_needs_database_support(string dialect, bool fails)
    {
        var (ids, _, _) = Run("public class Item { [NullcoSequence(\"item_seq\")] public int Id { get; set; } }" + Repository("Item", "int", dialect: dialect));
        Assert.Equal(fails ? new[] { "NULL019" } : Array.Empty<string>(), ids.Where(id => id.StartsWith("NULL", StringComparison.Ordinal) || !fails));
    }

    [Fact]
    public void Connection_factory_context_and_logger_are_wired()
    {
        var generated = RunClean("""
            public record Item(int Id);
            [NullcoDialect("Sqlite")]
            public partial class Repo : ICrudRepository<Item, int>
            {
                private readonly Func<DbConnection> _open;
                private readonly AggregateContext _context;
                [NullcoLogger] private readonly Microsoft.Extensions.Logging.ILogger<Repo> _logger;
                public Repo(Func<DbConnection> open, AggregateContext context, Microsoft.Extensions.Logging.ILogger<Repo> logger) { _open = open; _context = context; _logger = logger; }
            }
            """, ("NullcoEmitObservability", "false"));
        Assert.Contains("OwnsConnection = true", generated);
        Assert.Contains("Context = _context", generated);
        Assert.Contains("Logger = _logger", generated);
        Assert.Contains("EmitObservability = false", generated);
    }

    [Fact]
    public void Plain_repositories_accept_the_extended_keywords()
    {
        var (driver, _) = RunGeneratorWithDiagnostics(Prelude + """
            public record Item(int Id, string Name, int Age, bool Active);
            [NullcoDialect("SqlServer")]
            public partial class Repo(DbConnection connection)
            {
                private readonly DbConnection _connection = connection;
                public partial List<Item> FindByAgeGreaterThanEqual(int age);
                public partial List<Item> FindByActiveTrue();
                public partial List<Item> Top3ByAge(int age);
            }
            """);
        var generated = string.Join("\n", driver.GeneratedTrees.Select(t => t.ToString()));
        Assert.Empty(driver.Diagnostics);
        Assert.Matches("age\\W* >= @", generated);
        Assert.Matches("active\\W* = 1", generated);
        Assert.Matches("FETCH (NEXT|FIRST) 3 ROWS", generated);
        Assert.DoesNotContain("LIMIT", generated);
    }
}
