using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class RepositoryParserTests
{
    private static QueryMethodModel MakeMethod(string name, string sql = "SELECT 1") =>
        new(
            MethodName: name,
            Sql: sql,
            ReturnShape: default,
            Entity: null,
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: EquatableArray<MethodSignatureParameter>.Empty,
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

    [Fact]
    public void Build_with_successful_connection_returns_model_with_members_and_no_diagnostics()
    {
        var connection = new ConnectionResolution("_connection", "Field", Diagnostic: null);
        var methods = new EquatableArray<QueryMethodModel>(new[] { MakeMethod("Get") });

        var repo = RepositoryParser.Build(
            containingNamespace: "Sample",
            containingClassName: "UserRepository",
            containingAccessibility: "public",
            connection: connection,
            methods: methods);

        Assert.Equal("Sample", repo.Namespace);
        Assert.Equal("UserRepository", repo.ClassName);
        Assert.Equal("public", repo.Accessibility);
        Assert.Equal("_connection", repo.ConnectionMemberName);
        Assert.Equal("Field", repo.ConnectionMemberKind);
        Assert.Null(repo.DialectTypeName);
        Assert.Equal(1, repo.Methods.Length);
        Assert.Equal("Get", repo.Methods[0].MethodName);
        Assert.Equal(0, repo.Diagnostics.Length);
    }

    [Fact]
    public void Build_with_failed_connection_attaches_NULL003_diagnostic_and_keeps_methods()
    {
        var diag = new DiagnosticInfo(
            Nullco.Diagnostics.Diagnostics.Null003ConnectionUnresolved,
            Location: null,
            MessageArgs: new EquatableArray<string>(new[] { "Sample.UserRepository", "0" }));
        var connection = new ConnectionResolution(string.Empty, string.Empty, diag);
        var methods = new EquatableArray<QueryMethodModel>(new[] { MakeMethod("Get") });

        var repo = RepositoryParser.Build(
            containingNamespace: "Sample",
            containingClassName: "UserRepository",
            containingAccessibility: "public",
            connection: connection,
            methods: methods);

        Assert.Equal(1, repo.Diagnostics.Length);
        Assert.Equal("NULL003", repo.Diagnostics[0].Descriptor.Id);
        Assert.Equal(1, repo.Methods.Length);
    }

    [Fact]
    public void Build_with_dialect_name_records_it_on_RepositoryModel()
    {
        var connection = new ConnectionResolution("_connection", "Field", Diagnostic: null);
        var methods = new EquatableArray<QueryMethodModel>(new[] { MakeMethod("Get") });

        var repo = RepositoryParser.Build(
            containingNamespace: "Sample",
            containingClassName: "UserRepository",
            containingAccessibility: "public",
            connection: connection,
            methods: methods,
            dialectName: "Sqlite");

        Assert.Equal("Sqlite", repo.DialectTypeName);
    }

    [Fact]
    public void Build_preserves_multiple_methods()
    {
        var connection = new ConnectionResolution("_connection", "Field", Diagnostic: null);
        var methods = new EquatableArray<QueryMethodModel>(new[]
        {
            MakeMethod("First", "SELECT 1"),
            MakeMethod("Second", "SELECT 2"),
            MakeMethod("Third", "SELECT 3"),
        });

        var repo = RepositoryParser.Build(
            containingNamespace: "Sample",
            containingClassName: "UserRepository",
            containingAccessibility: "internal",
            connection: connection,
            methods: methods);

        Assert.Equal("internal", repo.Accessibility);
        Assert.Equal(3, repo.Methods.Length);
        Assert.Equal("First", repo.Methods[0].MethodName);
        Assert.Equal("Second", repo.Methods[1].MethodName);
        Assert.Equal("Third", repo.Methods[2].MethodName);
        Assert.Equal(0, repo.Diagnostics.Length);
    }
}
