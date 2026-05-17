using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class MetadataReferenceScannerTests
{
    private static Compilation Compile(string? userSource = null, params MetadataReference[] extraReferences)
    {
        var trees = new List<SyntaxTree>();
        if (!string.IsNullOrEmpty(userSource))
        {
            trees.Add(CSharpSyntaxTree.ParseText(userSource!, new CSharpParseOptions(LanguageVersion.Latest)));
        }
        var abstractionsRef = MetadataReference.CreateFromFile(
            typeof(global::Nullco.Abstractions.Page<>).Assembly.Location);
        var refs = Net80.References.All.Append(abstractionsRef).Concat(extraReferences);
        return CSharpCompilation.Create(
            assemblyName: "Nullco.Tests.Scanner",
            syntaxTrees: trees,
            references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    [Fact]
    public void Scan_returns_empty_for_compilation_without_handlers()
    {
        var compilation = Compile();

        var result = MetadataReferenceScanner.Scan(compilation);

        Assert.Equal(0, result.TypeHandlers.Length);
    }

    [Fact]
    public void Scan_discovers_INullcoTypeHandler_implementation_in_current_compilation()
    {
        var source = """
            using Nullco.Abstractions;
            using System.Data;
            using System.Data.Common;

            namespace MyApp.Handlers
            {
                public sealed class GuidHandler : INullcoTypeHandler<System.Guid>
                {
                    public DbType TargetDbType => DbType.String;
                    public void Set(DbParameter p, System.Guid v) => p.Value = v.ToString();
                    public System.Guid Get(DbDataReader r, int o) => System.Guid.Parse(r.GetString(o));
                }
            }
            """;
        var compilation = Compile(source);

        var result = MetadataReferenceScanner.Scan(compilation);

        Assert.Equal(1, result.TypeHandlers.Length);
        var h = result.TypeHandlers[0];
        Assert.Equal("MyApp.Handlers.GuidHandler", h.HandlerTypeFullName);
        Assert.Equal("System.Guid", h.TargetTypeFullName);
    }

    [Fact]
    public void Scan_excludes_abstract_handler_implementations()
    {
        var source = """
            using Nullco.Abstractions;
            using System.Data;
            using System.Data.Common;

            namespace MyApp.Handlers
            {
                public abstract class AbstractHandler : INullcoTypeHandler<int>
                {
                    public DbType TargetDbType => DbType.Int32;
                    public abstract void Set(DbParameter p, int v);
                    public abstract int Get(DbDataReader r, int o);
                }
            }
            """;
        var compilation = Compile(source);

        var result = MetadataReferenceScanner.Scan(compilation);

        Assert.Equal(0, result.TypeHandlers.Length);
    }

    [Fact]
    public void Scan_excludes_internal_handler_implementations()
    {
        var source = """
            using Nullco.Abstractions;
            using System.Data;
            using System.Data.Common;

            namespace MyApp.Handlers
            {
                internal sealed class HiddenHandler : INullcoTypeHandler<long>
                {
                    public DbType TargetDbType => DbType.Int64;
                    public void Set(DbParameter p, long v) => p.Value = v;
                    public long Get(DbDataReader r, int o) => r.GetInt64(o);
                }
            }
            """;
        var compilation = Compile(source);

        var result = MetadataReferenceScanner.Scan(compilation);

        Assert.Equal(0, result.TypeHandlers.Length);
    }

    [Fact]
    public void Scan_excludes_handler_without_public_parameterless_ctor()
    {
        var source = """
            using Nullco.Abstractions;
            using System.Data;
            using System.Data.Common;

            namespace MyApp.Handlers
            {
                public sealed class CtorHandler : INullcoTypeHandler<string>
                {
                    public CtorHandler(int unused) { }
                    public DbType TargetDbType => DbType.String;
                    public void Set(DbParameter p, string v) => p.Value = v;
                    public string Get(DbDataReader r, int o) => r.GetString(o);
                }
            }
            """;
        var compilation = Compile(source);

        var result = MetadataReferenceScanner.Scan(compilation);

        Assert.Equal(0, result.TypeHandlers.Length);
    }

    [Fact]
    public void Scan_returns_equatable_array_for_cache_health()
    {
        // EquatableArray<T> ベースであることを Type で確認 (ISymbol/SyntaxNode 不混入の構造保証)
        var compilation = Compile();

        var result = MetadataReferenceScanner.Scan(compilation);

        Assert.IsType<Nullco.Models.EquatableArray<Nullco.Parsing.TypeHandlerInfo>>(result.TypeHandlers);
    }

    [Fact]
    public void TypeHandlerInfo_supports_equality()
    {
        var a = new TypeHandlerInfo("MyNs.H", "System.Guid");
        var b = new TypeHandlerInfo("MyNs.H", "System.Guid");
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }
}
