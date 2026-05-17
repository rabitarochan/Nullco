using Nullco.CodeFixes;

namespace Nullco.Tests.CodeFixes;

public class ClassPartialCodeFixTests
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name, string? Email);
        """;

    [Fact]
    public async Task Adds_partial_to_public_class()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var fixedSource = await CodeFixTestBase.ApplyCodeFixAsync(
            source, "NULL002", new ClassPartialCodeFixProvider());

        Assert.Contains("public partial class UserRepository", fixedSource);
    }

    [Fact]
    public async Task Adds_partial_to_internal_class()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            internal class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var fixedSource = await CodeFixTestBase.ApplyCodeFixAsync(
            source, "NULL002", new ClassPartialCodeFixProvider());

        Assert.Contains("internal partial class UserRepository", fixedSource);
    }

    [Fact]
    public async Task Adds_partial_to_class_with_no_modifier()
    {
        // file-scoped class with default (internal) accessibility, no modifier
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var fixedSource = await CodeFixTestBase.ApplyCodeFixAsync(
            source, "NULL002", new ClassPartialCodeFixProvider());

        // Modifiers が空の場合は partial だけが追加される。 SyntaxFactory.Token は
        // 既存の class キーワードに対する leading trivia を保持しない可能性があるため、
        // "partial class UserRepository" の存在のみ確認 (元の改行/インデントは別検証)。
        Assert.Contains("partial class UserRepository", fixedSource);
    }

    [Fact]
    public void FixableDiagnosticIds_only_contains_NULL002()
    {
        var fix = new ClassPartialCodeFixProvider();
        Assert.Equal(new[] { "NULL002" }, fix.FixableDiagnosticIds.ToArray());
    }

    [Fact]
    public void GetFixAllProvider_returns_BatchFixer()
    {
        var fix = new ClassPartialCodeFixProvider();
        var fixAll = fix.GetFixAllProvider();
        Assert.NotNull(fixAll);
        Assert.Same(
            Microsoft.CodeAnalysis.CodeFixes.WellKnownFixAllProviders.BatchFixer,
            fixAll);
    }

    [Fact]
    public async Task NULL001_and_NULL002_can_be_fixed_independently_on_same_source()
    {
        // class も method も両方 non-partial → NULL001 と NULL002 が両方発火する。
        // それぞれの CodeFix が独立に動くことを確認 (連動 fix は IDE 側の責務)。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public User? Find(int id) => null;
            }
            """;

        // class CodeFix
        var classFixed = await CodeFixTestBase.ApplyCodeFixAsync(
            source, "NULL002", new ClassPartialCodeFixProvider());
        Assert.Contains("public partial class UserRepository", classFixed);
        Assert.Contains("public User? Find(int id)", classFixed); // method は触らない

        // method CodeFix
        var methodFixed = await CodeFixTestBase.ApplyCodeFixAsync(
            source, "NULL001", new MethodPartialCodeFixProvider());
        Assert.Contains("public partial User? Find(int id)", methodFixed);
        Assert.Contains("public class UserRepository", methodFixed); // class は触らない
    }
}
