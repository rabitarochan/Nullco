using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class ParameterBinderTests
{
    private static (IMethodSymbol Method, Compilation Compilation) Compile(string body)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Data.Common;
            using System.Threading;
            using System.Threading.Tasks;

            public class C
            {
                {{body}}
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create(
            "P",
            new[] { tree },
            Net80.References.All,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var type = (INamedTypeSymbol)compilation.GetSymbolsWithName("C").Single();
        var method = type.GetMembers().OfType<IMethodSymbol>().First(m => m.MethodKind == MethodKind.Ordinary);
        return (method, compilation);
    }

    [Fact]
    public void Scalar_parameters_matching_placeholders_are_classified_Scalar()
    {
        var (m, c) = Compile("public void M(int id, string name) {}");
        var sql = "SELECT * FROM t WHERE id = @id AND name = @name";

        var result = ParameterBinder.Bind(m, sql, c, default);

        Assert.Equal(2, result.Parameters.Length);
        Assert.All(result.Parameters, p => Assert.Equal(ParameterKind.Scalar, p.Kind));
        Assert.Null(result.CancellationTokenParamName);
        Assert.Null(result.TransactionParamName);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void CancellationToken_is_detected_and_excluded_from_Parameters()
    {
        var (m, c) = Compile("public void M(int id, CancellationToken ct) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE id = @id", c, default);

        Assert.Equal("ct", result.CancellationTokenParamName);
        Assert.Single(result.Parameters);
        Assert.Equal("id", result.Parameters[0].Name);
    }

    [Fact]
    public void DbTransaction_is_detected_and_excluded_from_Parameters()
    {
        var (m, c) = Compile("public void M(int id, DbTransaction? tx) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE id = @id", c, default);

        Assert.Equal("tx", result.TransactionParamName);
        Assert.Single(result.Parameters);
        Assert.Equal("id", result.Parameters[0].Name);
    }

    [Fact]
    public void Multiple_DbTransaction_emits_NULL007_diagnostic()
    {
        var (m, c) = Compile("public void M(DbTransaction? a, DbTransaction? b) {}");

        var result = ParameterBinder.Bind(m, "SELECT 1", c, default);

        Assert.Single(result.Diagnostics);
        Assert.Equal("NULL007", result.Diagnostics[0].Descriptor.Id);
    }

    [Fact]
    public void Unmatched_collection_parameter_is_classified_InClauseCollection()
    {
        var (m, c) = Compile("public void M(IEnumerable<int> ids) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE id IN (@ids)", c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.InClauseCollection, result.Parameters[0].Kind);
    }

    [Fact]
    public void Matched_collection_when_placeholder_exists_still_InClauseCollection_for_iterables()
    {
        var (m, c) = Compile("public void M(List<int> ids) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE id IN (@ids)", c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.InClauseCollection, result.Parameters[0].Kind);
    }

    [Fact]
    public void Scalar_string_is_not_classified_as_collection()
    {
        var (m, c) = Compile("public void M(string name) {}");

        var result = ParameterBinder.Bind(m, "SELECT * FROM t WHERE name = @name", c, default);

        Assert.Single(result.Parameters);
        Assert.Equal(ParameterKind.Scalar, result.Parameters[0].Kind);
    }
}
