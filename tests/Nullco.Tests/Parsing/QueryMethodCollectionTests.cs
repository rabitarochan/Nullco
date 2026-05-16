namespace Nullco.Tests.Parsing;

public class QueryMethodCollectionTests : GeneratorTestBase
{
    [Fact]
    public void Partial_method_with_NullcoQuery_emits_sentinel_file()
    {
        var source = """
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                [NullcoQuery("SELECT 1")]
                public partial int Get();
            }
            """;

        var result = RunGenerator(source);

        Assert.Contains(result.GeneratedTrees, t => t.FilePath.EndsWith("Get.collected.g.cs"));
    }

    [Fact]
    public void Sentinel_contains_method_name_and_sql_text()
    {
        var source = """
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                [NullcoQuery("SELECT id, name FROM users WHERE id = @id")]
                public partial int FindById(int id);
            }
            """;

        var result = RunGenerator(source);

        var sentinel = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("FindById.collected.g.cs"));
        var text = sentinel.GetText().ToString();

        Assert.Contains("FindById", text);
        Assert.Contains("SELECT id, name FROM users WHERE id = @id", text);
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

        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith(".collected.g.cs"));
    }

    [Fact]
    public void Multiple_partial_methods_are_each_collected()
    {
        var source = """
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                [NullcoQuery("SELECT 1")]
                public partial int First();

                [NullcoQuery("SELECT 2")]
                public partial int Second();
            }
            """;

        var result = RunGenerator(source);

        Assert.Contains(result.GeneratedTrees, t => t.FilePath.EndsWith("First.collected.g.cs"));
        Assert.Contains(result.GeneratedTrees, t => t.FilePath.EndsWith("Second.collected.g.cs"));
    }

    [Fact]
    public void Without_any_NullcoQuery_no_sentinel_is_emitted()
    {
        var result = RunGenerator(source: "");

        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith(".collected.g.cs"));
    }
}
