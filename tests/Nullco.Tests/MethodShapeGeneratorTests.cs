using Microsoft.CodeAnalysis;
using Nullco.Parsing;

namespace Nullco.Tests;

/// <summary>C# として正しい宣言なら、 どの書き方でも生成コードがそのまま build できることを確認する。</summary>
public class MethodShapeGeneratorTests : GeneratorTestBase
{
    private const string Prelude = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Data.Common;
        using System.Threading;
        using System.Threading.Tasks;
        using Nullco;
        using Nullco.Abstractions;

        namespace Sample;

        public sealed record User(int Id, string Name);
        public sealed record Order(int Id);
        public enum Kind : byte { A, B }

        """;

    private static string Build(string source, string dialect = "Sqlite")
    {
        var (result, diagnostics) = RunGeneratorWithDiagnostics(Prelude + source, new Dictionary<string, string> { ["build_property.NullcoDialect"] = dialect });
        var problems = result.Diagnostics.Concat(diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning)).ToArray();
        Assert.True(problems.Length == 0, string.Join("\n", problems.Select(static d => d.ToString())));
        return string.Join("\n", result.GeneratedTrees.Select(static t => t.ToString()));
    }

    private static string BuildMethod(string attribute, string method, string dialect = "Sqlite")
        => Build($$"""
            public abstract class Base { public abstract int Total(); protected virtual int Hidden() => 0; }
            public partial class UserRepository(DbConnection connection) : Base
            {
                private readonly DbConnection _connection = connection;
                {{(method.Contains(" Total(") ? string.Empty : "public override int Total() => 0;")}}
                {{attribute}}
                {{method}}
            }
            """, dialect);

    [Theory]
    [InlineData("SELECT COUNT(*) FROM t", "internal partial int Count();")]
    [InlineData("SELECT COUNT(*) FROM t", "private partial int Count();")]
    [InlineData("SELECT COUNT(*) FROM t", "protected internal partial int Count();")]
    [InlineData("SELECT COUNT(*) FROM t", "public virtual partial int Count();")]
    [InlineData("SELECT COUNT(*) FROM t", "public override partial int Total();")]
    [InlineData("SELECT COUNT(*) FROM t", "protected sealed override partial int Hidden();")]
    [InlineData("SELECT COUNT(*) FROM t", "public new partial int GetHashCode();")]
    [InlineData("SELECT id FROM t WHERE id IN (@ids)", "public partial List<int> Find(int[] ids);")]
    [InlineData("SELECT id FROM t WHERE id IN (@ids)", "public partial List<int> Find(params int[] ids);")]
    [InlineData("SELECT id FROM t WHERE id IN (@ids)", "public partial List<int> Find(int?[]? ids);")]
    [InlineData("SELECT id FROM t WHERE id = @id", "public partial int? Find(in int id);")]
    [InlineData("SELECT id FROM t WHERE id = @value", "public partial int? Find(object? value);")]
    [InlineData("SELECT id FROM t WHERE data = @data", "public partial int? Find(byte[] data);")]
    [InlineData("SELECT id FROM t WHERE data IN (@data)", "public partial List<int> Find(List<byte[]> data);")]
    [InlineData("SELECT id FROM t WHERE a = @class AND b IN (@event)", "public partial List<int> Find(string @class, List<int> @event);")]
    [InlineData("SELECT id FROM t WHERE a = @a {{if class != null}} AND b = @class {{/if}}", "public partial List<int> Find(int a, string? @class);")]
    [InlineData("SELECT id FROM t WHERE a = @cmd AND b = @reader AND c = @result", "public partial List<int> Find(int cmd, int reader, int result);")]
    [InlineData("SELECT id, name FROM t WHERE a = @cmd AND b IN (@reader) ORDER BY id", "public partial Task<Page<User>> Find(int cmd, List<int> reader, int pageSize, CancellationToken @checked);")]
    [InlineData("INSERT INTO t VALUES (@Id, @Name)", "public partial int Add(User @new);")]
    [InlineData("SELECT id, name FROM t", "public partial IReadOnlyList<User> Find();")]
    [InlineData("SELECT id, name FROM t", "public partial IEnumerable<User> Find();")]
    [InlineData("SELECT id, name FROM t", "public partial ICollection<User> Find();")]
    [InlineData("SELECT id, name FROM t", "public partial ValueTask<IReadOnlyList<User>> Find();")]
    [InlineData("SELECT id, name FROM t", "public partial ValueTask<User?> Find(CancellationToken ct = default);")]
    [InlineData("SELECT COUNT(*) FROM t", "public partial ValueTask<int> Find();")]
    [InlineData("DELETE FROM t", "public partial ValueTask Clear();")]
    [InlineData("SELECT id, name FROM t", "public partial IAsyncEnumerable<User> Find(CancellationToken ct);")]
    [InlineData("SELECT name FROM t", "public partial List<string?> Find();")]
    [InlineData("SELECT kind FROM t", "public partial ValueTask<Kind?> Find();")]
    public void Declaration_is_repeated_exactly(string sql, string method)
        => BuildMethod("[NullcoQuery(\"" + sql + "\")]", method);

    [Theory]
    [InlineData("public partial (IReadOnlyList<User> Users, IReadOnlyList<Order> Orders) Load(int id);")]
    [InlineData("public partial ValueTask<(IReadOnlyList<User> Users, IReadOnlyList<int> Ids)> LoadAsync(Kind? kind, byte[]? data);")]
    public void Stored_procedure_results_can_be_named(string method)
        => BuildMethod("[NullcoStoredProcedure(\"load\")]", method, "SqlServer");

    [Fact]
    public void Enum_arguments_of_stored_procedures_are_converted()
        => Assert.Contains("(byte)kind", BuildMethod("[NullcoStoredProcedure(\"load\")]", "public partial List<User> Load(Kind kind);", "SqlServer"));

    [Fact]
    public void Repositories_can_be_nested_generic_and_records()
    {
        const string body = "{ private readonly DbConnection _connection = null!; [NullcoQuery(\"SELECT id, name FROM t\")] public partial List<User> All(); }";
        var code = Build($$"""
            public partial class Outer<T> where T : class
            {
                public partial interface IInner
                {
                    protected internal partial class Users {{body}}
                }
                private partial class Users {{body}}
            }
            public partial class Users<T> where T : struct {{body}}
            public partial class Users {{body}}
            public sealed partial record UserRecords(DbConnection Connection)
            {
                [NullcoQuery("SELECT id, name FROM t")] public partial List<User> All();
            }
            """);
        Assert.Equal(5, code.Split("partial List<User> All()").Length - 1);
    }

    [Fact]
    public void Containing_type_must_be_partial_too()
    {
        var (result, _) = RunGeneratorWithDiagnostics(Prelude + """
            public class Outer
            {
                public partial class Users(DbConnection connection)
                {
                    private readonly DbConnection _connection = connection;
                    [NullcoQuery("SELECT 1")] public partial int One();
                }
            }
            """);
        Assert.Contains("'Sample.Outer'", Assert.Single(result.Diagnostics, static d => d.Id == "NLC002").GetMessage());
    }

    [Theory]
    [InlineData("SELECT id, name FROM t WHERE id IN (SELECT user_id FROM orders)", "id,name")]
    [InlineData("SELECT id, (SELECT MAX(x) FROM s) AS name FROM t", "id,name")]
    [InlineData("SELECT id, extract(year FROM created) AS name FROM t", "id,name")]
    [InlineData("SELECT id, COALESCE(a, b) name FROM t", "id,name")]
    [InlineData("SELECT id, CASE WHEN a THEN b ELSE c END FROM t", "id")]
    [InlineData("SELECT id, a::text, b || c, NULL FROM t", "id")]
    [InlineData("SELECT 1 AS id UNION SELECT other FROM t", "id")]
    [InlineData("WITH c AS (SELECT x FROM y) SELECT c.id FROM c", "id")]
    [InlineData("SELECT DISTINCT t.id, \"name\" FROM t", "id")]
    public void Column_names_are_read_only_from_the_result(string sql, string expected)
        => Assert.Equal(expected, string.Join(",", SelectProjectionAnalyzer.Analyze(sql).ColumnNames));

    [Theory]
    [InlineData("SELECT \"a@b\", `c:d`, [e@f] FROM t WHERE x = @id", "id")]
    [InlineData("SELECT $$it's :x$$, $tag$ @y $tag$ WHERE a = $1", "1")]
    [InlineData("SELECT E'it\\'s @x' WHERE a = @id", "id")]
    [InlineData("SELECT 'a\\' WHERE a = @id", "id")]
    [InlineData("INSERT INTO t VALUES (@a); SELECT @@IDENTITY", "a")]
    [InlineData("DECLARE @x int = (SELECT MAX(a) FROM t WHERE b = @b), @y decimal(5, 2); SELECT @X, @y, @z", "b,z")]
    [InlineData("SELECT @row := @row + 1 WHERE a = @id", "id")]
    [InlineData("SELECT tags[1:n], ARRAY[@a, :b] FROM t WHERE tags[@i] = 1", "a,b,i")]
    [InlineData("SELECT sid FROM v$session WHERE a = :id", "id")]
    [InlineData("SELECT a::int FROM t -- it's @x\nWHERE /* :y */ a = @id", "id")]
    public void Parameters_are_found_only_outside_of_quotes(string sql, string expected)
        => Assert.Equal(expected, string.Join(",", SqlTokenizer.ExtractPlaceholderNames(sql)));

    [Fact]
    public void Braces_in_literals_are_not_conditions()
        => Assert.DoesNotContain("StringBuilder", BuildMethod("[NullcoQuery(\"SELECT id FROM t WHERE m = '{{1,2},{3,4}}'\")]", "public partial List<int> Find();", "PostgreSql"));
}
