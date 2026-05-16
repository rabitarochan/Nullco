using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class ConnectionResolverTests
{
    private const string NullcoConnectionAttributeSource = """
        namespace Nullco
        {
            [global::System.AttributeUsage(global::System.AttributeTargets.Field | global::System.AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
            internal sealed class NullcoConnectionAttribute : global::System.Attribute { }
        }
        """;

    private static (INamedTypeSymbol Symbol, Compilation Compilation) CompileAndGetType(string userSource, string typeMetadataName)
    {
        var userTree = CSharpSyntaxTree.ParseText(userSource, new CSharpParseOptions(LanguageVersion.Latest));
        var attrTree = CSharpSyntaxTree.ParseText(NullcoConnectionAttributeSource, new CSharpParseOptions(LanguageVersion.Latest));

        var compilation = CSharpCompilation.Create(
            assemblyName: "ConnectionResolverTests.Dynamic",
            syntaxTrees: new[] { userTree, attrTree },
            references: Net80.References.All,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var symbol = compilation.GetTypeByMetadataName(typeMetadataName)
            ?? throw new InvalidOperationException($"Type {typeMetadataName} not found.");
        return (symbol, compilation);
    }

    [Fact]
    public void Single_DbConnection_field_is_detected()
    {
        var source = """
            using System.Data.Common;
            namespace Sample;
            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.Null(result.Diagnostic);
        Assert.Equal("_connection", result.MemberName);
        Assert.Equal("Field", result.MemberKind);
    }

    [Fact]
    public void Single_DbConnection_property_is_detected()
    {
        var source = """
            using System.Data.Common;
            namespace Sample;
            public partial class UserRepository
            {
                public DbConnection Connection { get; init; } = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.Null(result.Diagnostic);
        Assert.Equal("Connection", result.MemberName);
        Assert.Equal("Property", result.MemberKind);
    }

    [Fact]
    public void Derived_DbConnection_field_is_detected()
    {
        var source = """
            using System.Data;
            using System.Data.Common;
            namespace Sample;

            public class FakeDbConnection : DbConnection
            {
                public override string ConnectionString { get; set; } = "";
                public override string Database => "";
                public override string DataSource => "";
                public override string ServerVersion => "";
                public override ConnectionState State => ConnectionState.Closed;
                public override void ChangeDatabase(string databaseName) { }
                public override void Close() { }
                public override void Open() { }
                protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => null!;
                protected override DbCommand CreateDbCommand() => null!;
            }

            public partial class UserRepository
            {
                private readonly FakeDbConnection _connection = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.Null(result.Diagnostic);
        Assert.Equal("_connection", result.MemberName);
        Assert.Equal("Field", result.MemberKind);
    }

    [Fact]
    public void Zero_candidates_returns_NULL003_diagnostic()
    {
        var source = """
            namespace Sample;
            public partial class UserRepository
            {
                private readonly int _unrelated = 0;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.NotNull(result.Diagnostic);
        Assert.Equal("NULL003", result.Diagnostic!.Value.Descriptor.Id);
    }

    [Fact]
    public void Multiple_candidates_without_attribute_returns_NULL003_diagnostic()
    {
        var source = """
            using System.Data.Common;
            namespace Sample;
            public partial class UserRepository
            {
                private readonly DbConnection _first = null!;
                private readonly DbConnection _second = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.NotNull(result.Diagnostic);
        Assert.Equal("NULL003", result.Diagnostic!.Value.Descriptor.Id);
    }

    [Fact]
    public void NullcoConnection_attribute_picks_winner_among_multiple_candidates()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            public partial class UserRepository
            {
                private readonly DbConnection _first = null!;
                [NullcoConnection]
                private readonly DbConnection _chosen = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.Null(result.Diagnostic);
        Assert.Equal("_chosen", result.MemberName);
        Assert.Equal("Field", result.MemberKind);
    }

    [Fact]
    public void Multiple_NullcoConnection_attributes_returns_NULL003_diagnostic()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            public partial class UserRepository
            {
                [NullcoConnection]
                private readonly DbConnection _first = null!;
                [NullcoConnection]
                private readonly DbConnection _second = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.NotNull(result.Diagnostic);
        Assert.Equal("NULL003", result.Diagnostic!.Value.Descriptor.Id);
    }
}
