namespace Nullco.Tests;

public class AttributeGenerationTests : GeneratorTestBase
{
    [Fact]
    public void Emits_NullcoAttributes_g_cs_via_post_init()
    {
        var result = RunGenerator();

        Assert.Contains(result.GeneratedTrees, t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
    }

    [Fact]
    public void Generated_NullcoQueryAttribute_is_internal_sealed_in_Nullco_namespace()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("namespace Nullco", text);
        Assert.Contains("internal sealed class NullcoQueryAttribute", text);
    }

    [Fact]
    public void Generated_NullcoQueryAttribute_has_string_sql_constructor_and_property()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("public NullcoQueryAttribute(string sql)", text);
        Assert.Contains("public string Sql { get; }", text);
    }

    [Fact]
    public void User_code_using_NullcoQueryAttribute_does_not_raise_undefined_type_errors()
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

        var (_, diagnostics) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diagnostics, d =>
            d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error &&
            (d.Id == "CS0246" || d.Id == "CS0234" || d.Id == "CS0103") &&
            d.GetMessage().Contains("NullcoQuery"));
    }
}
