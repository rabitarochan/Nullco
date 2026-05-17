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
    public void Generated_NullcoConnectionAttribute_is_internal_sealed_and_targets_field_or_property()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoConnectionAttribute", text);
        Assert.Contains("AttributeTargets.Field | global::System.AttributeTargets.Property", text);
    }

    [Fact]
    public void NullcoConnectionAttribute_metadata_name_matches_ConnectionResolver_constant()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        // Triangulation: AttributeSource string and ConnectionResolver constant must agree on the metadata name.
        Assert.Contains("namespace Nullco", text);
        Assert.Contains("NullcoConnectionAttribute", text);
        Assert.Equal("Nullco.NullcoConnectionAttribute", Nullco.Parsing.ConnectionResolver.NullcoConnectionAttributeMetadataName);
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

    [Fact]
    public void Generated_NullcoTableAttribute_targets_class_or_struct_with_name_property()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoTableAttribute", text);
        Assert.Contains("AttributeTargets.Class | global::System.AttributeTargets.Struct", text);
        Assert.Contains("public NullcoTableAttribute(string name)", text);
        Assert.Contains("public string Name { get; }", text);
    }

    [Fact]
    public void Generated_NullcoColumnAttribute_targets_property_or_field_with_name_property()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoColumnAttribute", text);
        Assert.Contains("AttributeTargets.Property | global::System.AttributeTargets.Field", text);
        Assert.Contains("public NullcoColumnAttribute(string name)", text);
    }

    [Fact]
    public void Generated_NullcoDialectAttribute_targets_class_with_name_property()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoDialectAttribute", text);
        Assert.Contains("AttributeTargets.Class", text);
        Assert.Contains("public NullcoDialectAttribute(string name)", text);
    }

    [Fact]
    public void Generated_NullcoQueryFileAttribute_is_internal_sealed_with_filePath_constructor()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoQueryFileAttribute", text);
        Assert.Contains("AttributeTargets.Method", text);
        Assert.Contains("public NullcoQueryFileAttribute(string filePath)", text);
        Assert.Contains("public string FilePath { get; }", text);
    }

    [Fact]
    public void Generated_NullcoStoredProcedureAttribute_is_internal_sealed_with_name_constructor()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoStoredProcedureAttribute", text);
        Assert.Contains("AttributeTargets.Method", text);
        Assert.Contains("public NullcoStoredProcedureAttribute(string name)", text);
        Assert.Contains("public string Name { get; }", text);
    }

    [Fact]
    public void Generated_NullcoOutputAttribute_targets_parameter()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoOutputAttribute", text);
        Assert.Contains("AttributeTargets.Parameter", text);
    }

    [Fact]
    public void User_code_using_NullcoStoredProcedure_and_NullcoOutput_does_not_raise_undefined_type_errors()
    {
        var source = """
            using Nullco;
            using System.Data.Common;

            namespace Sample;

            public partial class UserRepository
            {
                [NullcoStoredProcedure("sp_get_user")]
                public partial int Get([NullcoOutput] DbParameter @out);
            }
            """;

        var (_, diagnostics) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diagnostics, d =>
            d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error &&
            (d.Id == "CS0246" || d.Id == "CS0234" || d.Id == "CS0103") &&
            (d.GetMessage().Contains("NullcoStoredProcedure") || d.GetMessage().Contains("NullcoOutput")));
    }

    // v3.3 PR#16 H-10: NullcoConnectionAttribute に Name property を追加 (引数なし版 = default、 named 版 = 接続名)。
    [Fact]
    public void Generated_NullcoConnectionAttribute_has_parameterless_and_named_constructors()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoConnectionAttribute", text);
        Assert.Contains("public NullcoConnectionAttribute()", text);
        Assert.Contains("public NullcoConnectionAttribute(string name)", text);
        Assert.Contains("public string? Name { get; }", text);
    }

    // v3.3 PR#16 H-10: NullcoUseConnectionAttribute (method target) を新設し、 named connection の routing に使う。
    [Fact]
    public void Generated_NullcoUseConnectionAttribute_targets_method_with_name_property()
    {
        var result = RunGenerator();

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("NullcoAttributes.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("internal sealed class NullcoUseConnectionAttribute", text);
        Assert.Contains("AttributeTargets.Method", text);
        Assert.Contains("public NullcoUseConnectionAttribute(string name)", text);
        Assert.Contains("public string Name { get; }", text);
    }

    [Fact]
    public void User_code_using_NullcoUseConnection_and_named_NullcoConnection_does_not_raise_undefined_type_errors()
    {
        var source = """
            using Nullco;
            using System.Data.Common;

            namespace Sample;

            public partial class UserRepository
            {
                [NullcoConnection("read")]
                private readonly DbConnection _read = null!;
                [NullcoConnection("write")]
                private readonly DbConnection _write = null!;

                [NullcoUseConnection("read")]
                [NullcoQuery("SELECT 1")]
                public partial int Get();
            }
            """;

        var (_, diagnostics) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diagnostics, d =>
            d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error &&
            (d.Id == "CS0246" || d.Id == "CS0234" || d.Id == "CS0103") &&
            (d.GetMessage().Contains("NullcoConnection") || d.GetMessage().Contains("NullcoUseConnection")));
    }

    [Fact]
    public void User_code_using_NullcoTable_NullcoColumn_NullcoDialect_does_not_raise_undefined_type_errors()
    {
        var source = """
            using Nullco;

            namespace Sample;

            [NullcoTable("users")]
            [NullcoDialect("Sqlite")]
            public partial class UserRepository
            {
                [NullcoColumn("email")]
                public string? Email { get; init; }
            }
            """;

        var (_, diagnostics) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(diagnostics, d =>
            d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error &&
            (d.Id == "CS0246" || d.Id == "CS0234" || d.Id == "CS0103") &&
            (d.GetMessage().Contains("NullcoTable")
             || d.GetMessage().Contains("NullcoColumn")
             || d.GetMessage().Contains("NullcoDialect")));
    }
}
