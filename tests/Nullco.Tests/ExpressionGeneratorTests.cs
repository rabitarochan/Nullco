using Microsoft.CodeAnalysis;

namespace Nullco.Tests;

/// <summary>SQL の中の C# の式 (<c>@(…)</c> と <c>{{if …}}</c> の条件)。</summary>
public class ExpressionGeneratorTests : GeneratorTestBase
{
    private static string Repository(string attribute, string signature, string members = "") => $$""""
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Data.Common;
        using System.Linq;
        using Nullco;
        using Other;

        namespace Other
        {
            public enum Level { Low, High }
            public static class TextExtensions { public static string Quote(this string text) => text; }
        }

        namespace Sample
        {
            public sealed record Row(int Id, string Name);
            public sealed record Filter(string? Name, int[] Ids, Level Level, DateTime? From);
            public interface ICurrentUser { int Id { get; } string? Name { get; } }

            public partial class RowRepository(DbConnection connection, ICurrentUser currentUser)
            {
                private readonly DbConnection _connection = connection;
                {{members}}

                [NullcoQuery({{attribute}})]
                public partial {{signature}};
            }
        }
        """";

    private static string Generate(string source, params (string Key, string Value)[] properties)
    {
        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source, properties.ToDictionary(p => "build_property." + p.Key, p => p.Value));
        Assert.Empty(driver.Diagnostics);
        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree?.FilePath.EndsWith("RowRepository.g.cs") == true);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("RowRepository.g.cs")).ToString();
    }

    private static Diagnostic GenerateError(string source)
    {
        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);
        // 式の誤りから、 生成コードの別の誤りを生まない
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return Assert.Single(driver.Diagnostics);
    }

    private static string TextAt(string source, Diagnostic diagnostic)
        => source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);

    [Fact]
    public void Value_is_a_parameter_named_after_the_members()
    {
        var code = Generate(Repository("\"SELECT id, name FROM rows WHERE id = @(currentUser.Id)\"", "Row? Find()"));

        Assert.Contains("var currentUserId = currentUser.Id;", code);
        Assert.Contains("WHERE id = @currentUserId", code);
        Assert.Contains("NullcoDbParameter.Add(cmd, \"@currentUserId\", currentUserId);", code);
    }

    [Fact]
    public void Other_expressions_are_numbered_and_equal_ones_share_a_parameter()
    {
        var code = Generate(Repository("\"SELECT id, name FROM rows WHERE id = @(a + 1) OR id = @(a + 1) OR id = @(a * 2)\"", "Row? Find(int a)"));

        Assert.Contains("WHERE id = @expr1 OR id = @expr1 OR id = @expr2", code);
        Assert.Contains("var expr1 = a + 1;", code);
        // 式の中だけで使う引数は渡さない
        Assert.DoesNotContain("\"@a\"", code);
    }

    [Fact]
    public void Argument_alone_is_the_same_as_a_placeholder()
        => Assert.Contains("NullcoDbParameter.Add(cmd, \"@id\", id);", Generate(Repository("\"SELECT id, name FROM rows WHERE id = @(id)\"", "Row? Find(int id)")));

    [Fact]
    public void Works_with_an_interface_projection()
        => Assert.Contains(
            "SELECT id, name FROM rows WHERE id = @currentUserId",
            Generate(Repository(
                "\"SELECT id, name FROM rows WHERE id = @(currentUser.Id) {{if name?.Length > 0}} AND name = @(name.Trim()) {{/if}}\"",
                "List<IRowName> Find(string? name)",
                "public interface IRowName { int Id { get; } string Name { get; } string Label => Id + Name; }")));

    [Fact]
    public void Oracle_uses_its_own_parameter_prefix()
    {
        var code = Generate(
            Repository("\"SELECT id, name FROM rows WHERE name <> '@id' AND id IN (@(id), @(id + 1)) {{if id > 0 && id < 9}} AND id < @(id * 2) {{/if}}\"", "Row? Find(int id)"),
            ("NullcoDialect", "Oracle"));

        Assert.Contains("name <> '@id' AND id IN (:id, :expr1) ", code);
        Assert.Contains(" AND id < :expr2 ", code);
        Assert.Contains("NullcoDbParameter.Add(cmd, \":expr1\", expr1);", code);
    }

    [Theory]
    [InlineData("name.Quote()", "TextExtensions.Quote(name)")]
    [InlineData("name.Quote().Substring(1)", "TextExtensions.Quote(name).Substring(1)")]
    [InlineData("Level.High", "Level.High")]
    [InlineData("Other.Level.High", "Level.High")]
    [InlineData("Math.Max(Twice(1), Limit)", "Math.Max(RowRepository.Twice(1), RowRepository.Limit)")]
    [InlineData("_filter.Ids.Where(x => x > 1).Max(x => x)", "Enumerable.Max(Enumerable.Where(this._filter.Ids, x => x > 1), x => x)")]
    [InlineData("new List<Level> { Level.Low }.Count", "new List<Level> { Level.Low }.Count")]
    [InlineData("name ?? /* ) */ \"a)b\"", "name ?? \"a)b\"")]
    [InlineData("name\n    .Trim()", "name .Trim()")]
    [InlineData("(_filter.From ?? DateTime.UnixEpoch).AddDays(-1)", "(this._filter.From ?? DateTime.UnixEpoch).AddDays(-1)")]
    [InlineData("_filter is { Level: Level.High } ? 1 : 2", "this._filter is { Level: Level.High } ? 1 : 2")]
    [InlineData("nameof(Filter.Name)", "nameof(Filter.Name)")]
    [InlineData("typeof(Filter).Name", "typeof(Filter).Name")]
    [InlineData("(int)Level.High", "(int)Level.High")]
    [InlineData("$\"{name}%\"", "$\"{name}%\"")]
    public void Expression_keeps_its_meaning_in_generated_code(string expression, string expected)
    {
        var code = Generate(Repository(
            "@\"SELECT id, name FROM rows WHERE name = @(" + expression.Replace("\"", "\"\"") + ")\"",
            System.Text.RegularExpressions.Regex.IsMatch(expression, @"\bname\b") ? "Row? Find(string name)" : "Row? Find()",
            "private readonly Filter _filter = null!; private const int Limit = 3; private static int Twice(int x) => x * 2;"));

        Assert.Contains(" = " + expected + ";", code);
    }

    [Fact]
    public void Enum_and_guid_values_are_converted_like_arguments()
    {
        var code = Generate(
            Repository("\"SELECT id, name FROM rows WHERE level = @(filter.Level) AND token = @(Guid.NewGuid()) AND at = @(filter.From)\"", "Row? Find(Filter filter)"),
            ("NullcoDialect", "Sqlite"));

        Assert.Contains("(int)filterLevel", code);
        Assert.Contains("expr1.ToString(\"D\")", code);
        Assert.Contains("filterFrom.HasValue ?", code);
    }

    [Theory]
    [InlineData("filter.Ids")]
    [InlineData("filter.Ids.Distinct()")]
    [InlineData("filter.Ids.ToList()")]
    [InlineData("filter.Ids.Select(x => (long?)x).ToHashSet()")]
    [InlineData("filter.Ids.Select(x => filter.Level)")]
    public void Collection_is_expanded_in_an_in_list(string expression)
        => Assert.Contains("NullcoDbParameter.AddList(cmd, ", Generate(Repository("\"SELECT id, name FROM rows WHERE id in ( @(" + expression + ") )\"", "Row? Find(Filter filter)")));

    [Fact]
    public void Condition_accepts_any_bool_expression()
    {
        var code = Generate(Repository(
            "\"\"\"SELECT id, name FROM rows WHERE 1 = 1 {{if filter?.Ids.Length > 0 && active}} AND name = @(filter.Name) {{/if}}\"\"\"",
            "Row? Find(Filter? filter, bool active)"));

        Assert.Contains("var condition1 = filter?.Ids.Length > 0 && active;", code);
        Assert.Contains("var filterName = condition1 ? filter.Name : default;", code);
        Assert.Contains("//   SELECT id, name FROM rows WHERE 1 = 1 {{if filter?.Ids.Length > 0 && active}} AND name = @filterName {{/if}}", code);
    }

    [Fact]
    public void Constant_interpolation_can_be_combined_with_expressions()
        => Assert.Contains("FROM rows WHERE id = @currentUserId", Generate(Repository("$\"SELECT id, name FROM {Table} WHERE id = @(currentUser.Id)\"", "Row? Find()", "private const string Table = \"rows\";")));

    [Fact]
    public void Text_in_sql_strings_and_comments_is_left_alone()
    {
        var code = Generate(Repository("\"SELECT id, name FROM rows /* @(x) */ WHERE name = '@(y)' AND id = @id\"", "Row? Find(int id)"));

        Assert.Contains("/* @(x) */ WHERE name = '@(y)' AND id = @id", code);
        Assert.Contains("#nullable enable\n", code);
    }

    [Fact]
    public void Generated_names_do_not_collide()
    {
        var code = Generate(Repository(
            "\"SELECT id, name FROM rows WHERE id = @(currentUser.Id) OR id = @currentUserId OR id = @(result + 1) OR id = @(new[] { 1 }.Max(cmdText => cmdText))\"",
            "List<Row> Find(int currentUserId, int result)"));

        Assert.Contains("var currentUserId2 = currentUser.Id;", code);
        Assert.Contains("var __result = ", code);
    }

    [Theory]
    [InlineData("user.Id", "user", "CS0103")]
    [InlineData("currentUser.Nme", "Nme", "CS1061")]
    [InlineData("id + ", "", "CS1733")]
    [InlineData("id = 3", "id = 3", "assignment")]
    [InlineData("id++", "id++", "'++'")]
    [InlineData("id - \\\"a\\\"", "id - \\\"a\\\"", "CS0019")]
    [InlineData("filter", "filter", "INullcoTypeHandler")]
    [InlineData("filter.Ids", "filter.Ids", "INullcoTypeHandler")]
    [InlineData("null", "null", "no value")]
    [InlineData("", "", "empty")]
    [InlineData("int.TryParse(\\\"1\\\", out var x)", "x", "declared")]
    [InlineData("filter?.Name.Quote()", ".Name.Quote()", "after '?.'")]
    public void Invalid_value_is_reported_where_it_is_written(string expression, string expectedText, string expectedReason)
    {
        var source = Repository("\"SELECT id, name\\tFROM rows WHERE id = @id AND name = @(" + expression + ")\"", "Row? Find(int id, Filter? filter)").Replace("Filter? filter", expression.Contains("filter") ? "Filter? filter" : "int id2 = 0").Replace("@id AND", expression.Contains("filter") ? "@id AND" : "@id AND id = @id2 AND");

        var diagnostic = GenerateError(source);

        Assert.Equal("NLC024", diagnostic.Id);
        Assert.Contains(expectedReason, diagnostic.GetMessage());
        Assert.Equal(expectedText, TextAt(source, diagnostic));
    }

    [Fact]
    public void Missing_parenthesis_is_reported()
    {
        var diagnostic = GenerateError(Repository("\"SELECT id, name FROM rows WHERE id = @(currentUser.Id\"", "Row? Find()"));

        Assert.Equal("NLC024", diagnostic.Id);
        Assert.Contains("closing ')'", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("\"\"\"\n            SELECT id, name\n            FROM rows\n              WHERE id = @(currentUser.Nme)\n            \"\"\"")]
    [InlineData("@\"SELECT id, name AS \"\"name\"\"\n FROM rows WHERE id = @(currentUser.Nme)\"")]
    [InlineData("\"\"\"SELECT id, name FROM rows WHERE id = @(currentUser.Nme)\"\"\"")]
    public void Location_is_exact_in_every_kind_of_literal(string literal)
    {
        var source = Repository(literal, "Row? Find()");

        Assert.Equal("Nme", TextAt(source, GenerateError(source)));
    }

    [Theory]
    [InlineData("name", "CS0029")]
    [InlineData("nme.Length > 1", "CS0103")]
    [InlineData("name = null", "assignment")]
    public void Invalid_condition_is_reported(string condition, string expectedReason)
    {
        var diagnostic = GenerateError(Repository("\"SELECT id, name FROM rows WHERE 1 = 1 {{if " + condition + "}} AND name = @name {{/if}}\"", "Row? Find(string? name)"));

        Assert.Equal("NLC017", diagnostic.Id);
        Assert.Contains(expectedReason, diagnostic.GetMessage());
    }

    [Fact]
    public void Sql_files_do_not_support_expressions()
    {
        var source = Repository("\"x\"", "Row? Find()").Replace("NullcoQuery(\"x\")", "NullcoQueryFile(\"find.sql\")");

        var (driver, _) = RunGeneratorWithDiagnostics(source, additionalFiles: new Dictionary<string, string> { ["/q/find.sql"] = "SELECT id, name FROM rows WHERE id = @(currentUser.Id)" });

        Assert.Contains(driver.Diagnostics, d => d.Id == "NLC024" && d.GetMessage().Contains(".sql"));
    }
}
