using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Nullco.Tests;

/// <summary>生成コードの型名は短く、 別の型と紛れるときだけ global:: を残す。</summary>
public class GeneratedTypeNameTests : GeneratorTestBase
{
    private const string Usings = "using System.Collections.Generic; using System.Data.Common; using System.Threading; using Nullco; using Nullco.Abstractions;\n";

    private static string RunClean(string source, params string[] files)
    {
        var (driver, compileDiagnostics) = RunGeneratorWithDiagnostics(Usings + source);
        Assert.Empty(driver.Diagnostics);
        Assert.DoesNotContain(compileDiagnostics, d => d.Severity >= DiagnosticSeverity.Warning && d.Id is not ("CS1701" or "CS1702"));
        return driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Repo.g.cs", StringComparison.Ordinal)).ToString();
    }

    private static string Repository(string members, string ns = "App.Data", string prefix = "") => $$"""
        namespace {{ns}}
        {
            {{prefix}}
            public partial class Repo(DbConnection db)
            {
                private readonly DbConnection _db = db;
                {{members}}
            }
        }
        """;

    private const string UserEntity = "namespace App.Domain { public record User(int Id, string? Name); }\n";

    [Fact]
    public void Known_types_use_using_directives_and_other_types_use_aliases()
    {
        var text = RunClean(UserEntity + Repository("[NullcoQuery(\"SELECT id, name FROM users\")] public partial System.Threading.Tasks.Task<List<App.Domain.User>> AllAsync(CancellationToken ct);"));

        Assert.DoesNotContain("    global::", text);
        Assert.Contains("    using System.Collections.Generic;\n", text);
        Assert.Contains("    using User = global::App.Domain.User;\n", text);
        Assert.Contains("async partial Task<List<User>> AllAsync(CancellationToken ct)", text);
    }

    [Fact]
    public void Types_of_the_same_namespace_need_no_directive()
    {
        var text = RunClean(Repository("[NullcoQuery(\"SELECT id FROM t\")] public partial List<Outer.Row> All();", prefix: "public static class Outer { public record Row(int Id); }"));
        Assert.Contains("partial List<Outer.Row> All()", text);
        Assert.DoesNotContain("using Row", text);
    }

    [Theory]
    // 同じ namespace の型が標準の型と同じ名前
    [InlineData("public class Task; public class List; public class Exception; public class NullcoQueryScope;", "", "global::System.Threading.Tasks.Task<global::System.Collections.Generic.List<User>>")]
    // class のメンバーが型と同じ名前
    [InlineData("", "private static string Task => \"\"; private static int Exception => 0; private static class CultureInfo; public static int User() => 1;", "new global::App.Domain.User(")]
    // 同じ namespace に、 別名にしたい型と同じ名前の型
    [InlineData("public class User;", "", "new global::App.Domain.User(")]
    public void Conflicting_names_keep_the_global_prefix(string types, string members, string expected)
    {
        var text = RunClean(UserEntity + Repository(members + """
            [NullcoQuery("SELECT id, name FROM users")] public partial System.Threading.Tasks.Task<System.Collections.Generic.List<App.Domain.User>> AllAsync();
            [NullcoQuery("SELECT COUNT(*) FROM users")] public partial int Count();
            """, prefix: types));
        Assert.Contains(expected, text);
    }

    [Fact]
    public void Two_types_with_the_same_simple_name_are_told_apart()
    {
        var text = RunClean("namespace A { public record User(int Id); } namespace B { public record User(int Id); }\n"
            + Repository("[NullcoQuery(\"SELECT id FROM a\")] public partial A.User? One(); [NullcoQuery(\"SELECT id FROM b\")] public partial B.User? Two();"));
        Assert.Contains("using User = global::A.User;", text);
        Assert.Contains("partial global::B.User? Two()", text);
    }

    [Fact]
    public void Namespaces_named_like_a_root_namespace_are_not_picked_up()
    {
        var text = RunClean("namespace App.System { public class X; } namespace App.Nullco { public class Y; }\n"
            + Repository("[NullcoQuery(\"SELECT id FROM t\")] public partial List<Row> All();", prefix: "public record Row(int Id);"));
        Assert.Contains("using global::System.Data;", text);
        Assert.Contains("using global::Nullco.Abstractions;", text);
    }

    [Fact]
    public void Parameters_named_like_generated_locals_do_not_collide()
    {
        RunClean(Repository("""
            [NullcoQuery("SELECT id FROM t WHERE a = @result AND b = @scope {{if idsList != null}} AND d = @idsList {{/if}}")]
            public partial List<Row> All(string result, int scope, string? idsList);
            """, prefix: "public record Row(int Id);"));
        RunClean(Repository("""
            [NullcoQuery("SELECT id FROM t WHERE id IN (@ids) AND a = @idsList AND b = @idColumn AND c = @ex AND d = @sql")]
            public partial List<Row> All(IEnumerable<int> ids, int idsList, int idColumn, int ex, int sql);
            """, prefix: "public record Row(int Id);"));
    }

    [Fact]
    public void Constructor_parameters_are_named_and_extra_properties_are_initialized()
    {
        var text = GeneratedText.SingleLine(RunClean(Repository("[NullcoQuery(\"SELECT * FROM t\")] public partial List<Row> All(); [NullcoQuery(\"SELECT * FROM t\")] public partial List<Lower> Lowers();",
            prefix: "public class Row(int id) { public int Id { get; } = id; public string? Note { get; set; } } public record Lower(int @class, string Name) { public int Class => @class; }")));
        Assert.Contains("new Row(id: reader.GetInt32(idColumn)) { Note = ", text);
        Assert.Contains("new Lower(@class: ", text);
    }
}
