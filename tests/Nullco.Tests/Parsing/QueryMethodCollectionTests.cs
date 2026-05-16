namespace Nullco.Tests.Parsing;

public class QueryMethodCollectionTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name, string? Email);
        """;

    [Fact]
    public void Partial_SingleEntity_method_emits_repository_g_cs_file()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> FindByIdAsync(int id, System.Threading.CancellationToken ct);
            }
            """;

        var result = RunGenerator(source);

        Assert.Contains(result.GeneratedTrees, t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
    }

    [Fact]
    public void Generated_source_contains_partial_class_and_method_signature()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> FindByIdAsync(int id, System.Threading.CancellationToken ct);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("public partial class UserRepository", text);
        Assert.Contains("FindByIdAsync", text);
        Assert.Contains("SELECT id, name, email FROM users WHERE id = @id", text);
        Assert.Contains("await using var cmd = _connection.CreateCommand();", text);
        Assert.Contains("await _connection.OpenAsync(ct).ConfigureAwait(false);", text);
    }

    [Fact]
    public void Non_partial_method_with_NullcoQuery_is_not_collected()
    {
        var source = """
            using Nullco;

            namespace Sample;

            public class UserRepository
            {
                [NullcoQuery("SELECT 1")]
                public int Get() => 0;
            }
            """;

        var result = RunGenerator(source);

        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith(".g.cs") && !t.FilePath.EndsWith("NullcoAttributes.g.cs"));
    }

    [Fact]
    public void Multiple_SingleEntity_partial_methods_share_a_single_class_file()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? First(int id);

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> SecondAsync(int id, System.Threading.CancellationToken ct);
            }
            """;

        var result = RunGenerator(source);

        var generated = result.GeneratedTrees.Where(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs")).ToList();
        Assert.Single(generated);
        var text = generated[0].GetText().ToString();
        Assert.Contains("First", text);
        Assert.Contains("SecondAsync", text);
    }

    [Fact]
    public void Without_any_NullcoQuery_no_repository_file_is_emitted()
    {
        var result = RunGenerator(source: "");

        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith(".g.cs") && !t.FilePath.EndsWith("NullcoAttributes.g.cs"));
    }

    [Fact]
    public void Method_with_unsupported_return_shape_is_skipped()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT 1")]
                public partial int Get();
            }
            """;

        var result = RunGenerator(source);

        // Scalar 戻り値 (int) は v1 未対応 → 生成スキップ
        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
    }

    [Fact]
    public void Generated_source_compiles_without_CS_errors()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> FindByIdAsync(int id, System.Threading.CancellationToken ct);

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? FindById(int id);
            }
            """;

        var (_, diagnostics) = RunGeneratorWithDiagnostics(source);

        var errors = diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS"))
            .Select(d => d.Id + ": " + d.GetMessage())
            .ToList();
        Assert.True(errors.Count == 0, "Expected no CS errors but found: " + string.Join(" | ", errors));
    }
}
