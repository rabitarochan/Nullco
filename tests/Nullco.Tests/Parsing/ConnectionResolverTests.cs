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
            internal sealed class NullcoConnectionAttribute : global::System.Attribute
            {
                public NullcoConnectionAttribute() { }
                public NullcoConnectionAttribute(string name) { Name = name; }
                public string? Name { get; }
            }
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

    // ---------------- v3.3 PR#16 H-10: 名前付き接続 + Func<DbConnection> ----------------

    [Fact]
    public void Named_NullcoConnection_attributes_are_collected_in_Named_map()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            public partial class UserRepository
            {
                [NullcoConnection("read")]
                private readonly DbConnection _read = null!;
                [NullcoConnection("write")]
                private readonly DbConnection _write = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        // 名前付き 2 件しかない (default = 無し) → 既存挙動互換 MemberName/MemberKind は空、 ただし NULL003 を出さない
        // (default が必要かどうかは pipeline 側 method routing 段階の責務)
        Assert.Null(result.Diagnostic);
        Assert.Equal(string.Empty, result.MemberName);
        Assert.Null(result.DefaultMemberName);
        Assert.Equal(2, result.Named.Length);
        var named = result.Named.ToArray();
        Assert.Contains(named, n => n.Name == "read" && n.MemberName == "_read" && n.IsFactory == false);
        Assert.Contains(named, n => n.Name == "write" && n.MemberName == "_write" && n.IsFactory == false);
    }

    [Fact]
    public void Default_NullcoConnection_plus_named_coexist()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            public partial class UserRepository
            {
                [NullcoConnection]
                private readonly DbConnection _primary = null!;
                [NullcoConnection("audit")]
                private readonly DbConnection _audit = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.Null(result.Diagnostic);
        Assert.Equal("_primary", result.MemberName);
        Assert.Equal("_primary", result.DefaultMemberName);
        Assert.Equal(1, result.Named.Length);
        Assert.Equal("audit", result.Named[0].Name);
        Assert.Equal("_audit", result.Named[0].MemberName);
    }

    [Fact]
    public void Duplicate_named_connection_returns_NULL003_diagnostic()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            public partial class UserRepository
            {
                [NullcoConnection("read")]
                private readonly DbConnection _a = null!;
                [NullcoConnection("read")]
                private readonly DbConnection _b = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.NotNull(result.Diagnostic);
        Assert.Equal("NULL003", result.Diagnostic!.Value.Descriptor.Id);
    }

    [Fact]
    public void Multiple_default_NullcoConnection_returns_NULL003_diagnostic_even_when_named_exist()
    {
        var source = """
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            public partial class UserRepository
            {
                [NullcoConnection]
                private readonly DbConnection _a = null!;
                [NullcoConnection]
                private readonly DbConnection _b = null!;
                [NullcoConnection("read")]
                private readonly DbConnection _read = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.NotNull(result.Diagnostic);
        Assert.Equal("NULL003", result.Diagnostic!.Value.Descriptor.Id);
    }

    [Fact]
    public void Func_of_DbConnection_member_is_detected_as_factory()
    {
        var source = """
            using System;
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            public partial class UserRepository
            {
                [NullcoConnection]
                private readonly Func<DbConnection> _factory = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.Null(result.Diagnostic);
        Assert.Equal("_factory", result.MemberName);
        Assert.True(result.IsFactory);
    }

    [Fact]
    public void Named_Func_of_DbConnection_member_is_detected_as_named_factory()
    {
        var source = """
            using System;
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            public partial class UserRepository
            {
                [NullcoConnection("write")]
                private readonly Func<DbConnection> _writeFactory = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.Null(result.Diagnostic);
        Assert.Equal(1, result.Named.Length);
        Assert.Equal("write", result.Named[0].Name);
        Assert.Equal("_writeFactory", result.Named[0].MemberName);
        Assert.True(result.Named[0].IsFactory);
    }

    [Fact]
    public void Func_returning_derived_DbConnection_subclass_is_detected_as_factory()
    {
        var source = """
            using System;
            using System.Data;
            using System.Data.Common;
            using Nullco;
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
                [NullcoConnection]
                private readonly Func<FakeDbConnection> _factory = null!;
            }
            """;

        var (symbol, compilation) = CompileAndGetType(source, "Sample.UserRepository");

        var result = ConnectionResolver.Resolve(symbol, compilation);

        Assert.Null(result.Diagnostic);
        Assert.True(result.IsFactory);
        Assert.Equal("_factory", result.MemberName);
    }
}
