using Microsoft.CodeAnalysis;

namespace Nullco.Tests;

public class InterfaceProjectionTests : GeneratorTestBase
{
    private const string Prelude = """
        using System;
        using System.Collections.Generic;
        using System.Data.Common;
        using System.Threading.Tasks;
        using Nullco;
        using Nullco.Abstractions;
        namespace App;

        public record Address(string Street, string City);
        public record Line(string Sku);
        [NullcoTable("orders")]
        public class Order
        {
            public long Id { get; set; }
            public string Customer { get; set; } = "";
            [NullcoEmbedded(Prefix = "ship_")] public Address ShipTo { get; set; } = new("", "");
            [NullcoEmbedded(Prefix = "bill_")] public Address? BillTo { get; set; }
            public List<Line> Lines { get; set; } = new();
        }
        public interface ICity { string City { get; } }

        """;

    private static (string[] Messages, string Generated) Run(string source, params (string Key, string Value)[] properties)
    {
        var (driver, compile) = RunGeneratorWithDiagnostics(
            Prelude + source,
            properties.Length == 0 ? null : properties.ToDictionary(p => "build_property." + p.Key, p => p.Value));
        var problems = driver.Diagnostics.Concat(compile.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var generated = string.Join("\n", driver.GeneratedTrees.Where(t => t.FilePath.Contains("Repo.")).Select(t => t.ToString()));
        return (problems.Select(d => d.ToString()).ToArray(), generated);
    }

    private static string RunClean(string source, params (string Key, string Value)[] properties)
    {
        var (messages, generated) = Run(source, properties);
        Assert.True(messages.Length == 0, string.Join("\n", messages));
        return generated;
    }

    /// <summary>集約の repository に、 メソッド名クエリを 1 つ足す。</summary>
    private static string Aggregate(string returnType, string types = "", string method = "FindByCustomer")
        => types + """

            [NullcoDialect("Sqlite")]
            public partial class Repo(DbConnection connection) : ICrudRepository<Order, long>
            {
                private readonly DbConnection _connection = connection;
            """ + "    public partial " + returnType + " " + method + "(string customer);\n}";

    /// <summary>集約を使わず、 SQL を自分で書く repository。</summary>
    private static string Plain(string returnType, string types = "", string sql = "SELECT id, customer FROM orders")
        => types + $$"""

            public partial class Repo(DbConnection connection)
            {
                private readonly DbConnection _connection = connection;
                [NullcoQuery("{{sql}}")] public partial {{returnType}} Run();
            }
            """;

    [Fact]
    public void Only_members_without_an_implementation_are_selected()
    {
        var generated = RunClean(Aggregate("List<IView>", """
            public interface IHasCustomer { string Customer { get; } }
            public interface IView : IHasCustomer { long Id { get; } ICity ShipTo { get; } string Label => Id + Customer; string Greet(string prefix) => prefix + Label; static int Count => 0; }
            """));
        Assert.Contains("SELECT \"customer\", \"id\", \"ship_city\"\n", generated);
        Assert.Contains("public sealed record ViewProjection(string Customer, long Id, ICity ShipTo) : IView", generated);
        Assert.Contains("public sealed record CityProjection(string City) : ICity", generated);
    }

    [Fact]
    public void Nullable_embedded_object_reads_all_its_columns_to_decide_null()
    {
        var generated = RunClean(Aggregate("List<IView>", "public interface IView { ICity? BillTo { get; } }"));
        Assert.Contains("SELECT \"bill_city\", \"bill_street\"\n", generated);
        Assert.Contains("(r.IsDBNull(1) && r.IsDBNull(0)) ? default(ICity?) : new CityProjection(", generated);
    }

    [Theory]
    [InlineData("public record View(long Id, Address ShipTo, Address? BillTo);")]
    [InlineData("public record View(long Id, ICity ShipTo);")]
    [InlineData("public class View { public long Id { get; set; } public CityDto? ShipTo { get; set; } } public class CityDto { public string City { get; set; } = \"\"; }")]
    [InlineData("public record View(long Id, CityDto ShipTo, CityDto? BillTo); public readonly record struct CityDto(string City);")]
    [InlineData("public record View(string ShipToCity, ICity ShipTo);")]
    public void Dto_can_hold_embedded_objects(string types) => RunClean(Aggregate("List<View>", types));

    [Theory]
    [InlineData("IView?")]
    [InlineData("IView")]
    [InlineData("Task<IReadOnlyList<IView>>")]
    [InlineData("IView[]")]
    [InlineData("Page<IView>", "PageRequest page")]
    public void Every_result_shape_is_supported(string returnType, string? parameter = null)
    {
        var source = Aggregate(returnType, "public interface IView { long Id { get; } }");
        RunClean(parameter is null ? source : source.Replace("string customer);", "string customer, " + parameter + ");"));
    }

    [Fact]
    public void One_record_is_generated_per_interface_even_when_names_collide()
    {
        var generated = RunClean("""
            public static class A { public interface IView { long Id { get; } } }
            public static class B { public interface IView { string Customer { get; } } }
            public interface IRepo : ICrudRepository<Order, long> { List<A.IView> FindAByCustomer(string customer); A.IView? FindAById(long id); List<B.IView> FindBByCustomer(string customer); }
            public partial class Repo(DbConnection connection) : IRepo
            {
                private readonly DbConnection _connection = connection;
                [NullcoQuery("SELECT id FROM orders")] public partial List<A.IView> First();
                [NullcoQuery("SELECT customer FROM orders")] public partial List<B.IView> Second();
            }
            """);
        Assert.Equal(2, generated.Split("record ViewProjection(").Length - 1);
        Assert.Equal(2, generated.Split("record ViewProjection2(").Length - 1);
    }

    [Theory]
    [InlineData("public interface IView { string Missing { get; } }", "'IView.Missing' has no matching column")]
    [InlineData("public interface IView { int Id { get; } }", "different type")]
    [InlineData("public interface IView { List<Line> Lines { get; } }", "cannot read child tables")]
    [InlineData("public interface IView { long Id { get; set; } }", "only a getter")]
    [InlineData("public interface IView { long Id { get; init; } }", "only a getter")]
    [InlineData("public interface IView { long Id { get; } string Name(); }", "'IView.Name' must be")]
    [InlineData("public interface IView { long this[int i] { get; } }", "only a getter")]
    [InlineData("public interface IView { long Id { get; } event Action E; }", "'IView.E' must be")]
    [InlineData("public interface IView { string Label => \"\"; }", "no properties to read")]
    [InlineData("public interface IA { long Id { get; } } public interface IView : IA { new string Id { get; } }", "different type")]
    [InlineData("public interface IView { string ToString { get; } }", "reserved")]
    [InlineData("public interface IView { ICity BillTo { get; } }", "must be nullable")]
    [InlineData("public interface IView { string ShipTo { get; } }", "embedded object")]
    public void Unsupported_interfaces_are_reported_with_the_member(string types, string reason)
    {
        var (messages, _) = Run(Aggregate("List<IView>", types));
        Assert.Contains(messages, m => m.Contains("NLC013") && m.Contains(reason));
        Assert.DoesNotContain(messages, m => m.Contains("error CS"));
    }

    [Fact]
    public void Distinct_needs_every_column_of_a_nullable_embedded_object()
    {
        var (messages, _) = Run(Aggregate("List<IView>", "public interface IView { ICity? BillTo { get; } }", "FindDistinctByCustomer"));
        Assert.Contains(messages, m => m.Contains("NLC013") && m.Contains("BillTo.Street"));
        RunClean(Aggregate("List<View>", "public record View(Address? BillTo);", "FindDistinctByCustomer"));
    }

    [Fact]
    public void Implementation_added_by_a_derived_interface_is_used()
    {
        var generated = RunClean(Aggregate("List<IView>", "public interface IA { string Name { get; } } public interface IView : IA { long Id { get; } string IA.Name => \"x\"; }"));
        Assert.Contains("SELECT \"id\"\n", generated);
    }

    [Theory]
    [InlineData("IView?")]
    [InlineData("Task<List<IView>>")]
    [InlineData("IAsyncEnumerable<IView>")]
    [InlineData("Page<IView>")]
    public void Query_methods_can_return_interfaces(string returnType)
    {
        var source = Plain(returnType, "public interface IView { long Id { get; } string? Customer { get; } string Label => Id + Customer; }");
        var generated = RunClean(source);
        Assert.Contains("new __NullcoProjections.ViewProjection(", generated);
        Assert.Contains("public sealed record ViewProjection(long Id, string? Customer) : IView", generated);
    }

    [Theory]
    [InlineData("snake_case")]
    [InlineData("PascalCase")]
    public void Query_star_is_expanded_to_the_interface_columns(string naming)
    {
        var generated = RunClean(Plain("List<IView>", "public interface IView { long Id { get; } [NullcoColumn(\"cust\")] string CustomerName { get; } }", "SELECT * FROM orders"), ("NullcoNamingConvention", naming));
        Assert.Contains("cust", generated);
        Assert.DoesNotContain("SELECT *", generated);
    }

    [Fact]
    public void Query_reports_interfaces_that_cannot_be_implemented_once()
    {
        var (messages, _) = Run(Plain("List<IView>", "public interface IView { long Id { get; set; } }"));
        Assert.Contains(messages, m => m.Contains("NLC023") && m.Contains("'IView.Id'"));
        Assert.DoesNotContain(messages, m => m.Contains("NLC008") || m.Contains("CS0144"));
    }

    [Fact]
    public void Query_reports_columns_missing_from_the_interface()
    {
        var (messages, _) = Run(Plain("List<IView>", "public interface IView { long Id { get; } }"));
        Assert.Contains(messages, m => m.Contains("NLC008") && m.Contains("'customer'"));
    }

    [Fact]
    public void Derivation_without_an_aggregate_explains_that_an_interface_has_no_table()
    {
        var (messages, _) = Run("""
            public interface IView { long Id { get; } }
            public partial class Repo(DbConnection connection)
            {
                private readonly DbConnection _connection = connection;
                public partial List<IView> FindById(long id);
            }
            """);
        Assert.Contains(messages, m => m.Contains("NLC013") && m.Contains("does not name a table"));
        Assert.DoesNotContain(messages, m => m.Contains("error CS"));
    }
}
