using Nullco.CodeFixes;

namespace Nullco.Tests.CodeFixes;

public class MethodPartialCodeFixTests
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name, string? Email);
        """;

    [Fact]
    public async Task Adds_partial_to_simple_method_returning_nullable_entity()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public User? Find(int id) => null;
            }
            """;

        var fixedSource = await CodeFixTestBase.ApplyCodeFixAsync(
            source, "NULL001", new MethodPartialCodeFixProvider());

        Assert.Contains("public partial User? Find(int id) => null;", fixedSource);
    }

    [Fact]
    public async Task Adds_partial_to_async_task_method()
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
                public async Task<User?> FindAsync(int id) { await Task.Yield(); return null; }
            }
            """;

        var fixedSource = await CodeFixTestBase.ApplyCodeFixAsync(
            source, "NULL001", new MethodPartialCodeFixProvider());

        // partial の挿入位置は実装詳細だが、 partial と async / Task<User?> がいずれも残ること。
        Assert.Contains("partial", fixedSource);
        Assert.Contains("FindAsync(int id)", fixedSource);
        // Modifiers.Add で末尾追加するため [public, async, partial] になる。
        Assert.Contains("public async partial Task<User?> FindAsync", fixedSource);
    }

    [Fact]
    public async Task Adds_partial_to_method_with_static_modifier()
    {
        // static + [NullcoQuery] は実用ケースとして珍しいが、 partial の付与挙動を検証。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private static readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public static User? Find(int id) => null;
            }
            """;

        var fixedSource = await CodeFixTestBase.ApplyCodeFixAsync(
            source, "NULL001", new MethodPartialCodeFixProvider());

        Assert.Contains("public static partial User? Find(int id) => null;", fixedSource);
    }

    [Fact]
    public void FixableDiagnosticIds_only_contains_NULL001()
    {
        var fix = new MethodPartialCodeFixProvider();
        Assert.Equal(new[] { "NULL001" }, fix.FixableDiagnosticIds.ToArray());
    }

    [Fact]
    public void GetFixAllProvider_returns_BatchFixer()
    {
        var fix = new MethodPartialCodeFixProvider();
        var fixAll = fix.GetFixAllProvider();
        Assert.NotNull(fixAll);
        // BatchFixer は WellKnownFixAllProviders から取れる singleton
        Assert.Same(
            Microsoft.CodeAnalysis.CodeFixes.WellKnownFixAllProviders.BatchFixer,
            fixAll);
    }
}
