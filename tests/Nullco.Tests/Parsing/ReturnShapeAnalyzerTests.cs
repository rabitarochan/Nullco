using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class ReturnShapeAnalyzerTests
{
    private static (ITypeSymbol ReturnType, Compilation Compilation) GetReturnType(string userSource, string typeMetadataName = "Sample.UserRepository", string methodName = "M")
    {
        var tree = CSharpSyntaxTree.ParseText(userSource, new CSharpParseOptions(LanguageVersion.Latest));

        var compilation = CSharpCompilation.Create(
            assemblyName: "ReturnShapeAnalyzerTests.Dynamic",
            syntaxTrees: new[] { tree },
            references: Net80.References.All,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var type = compilation.GetTypeByMetadataName(typeMetadataName)
            ?? throw new InvalidOperationException($"Type {typeMetadataName} not found.");
        var method = type.GetMembers().OfType<IMethodSymbol>().Single(m => m.Name == methodName);
        return (method.ReturnType, compilation);
    }

    [Fact]
    public void Void_returns_Void_kind()
    {
        var source = """
            namespace Sample;
            public class UserRepository { public void M() { } }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Void, shape.Kind);
        Assert.Equal(string.Empty, shape.ElementType);
        Assert.False(shape.IsAsync);
        Assert.False(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void NonGeneric_Task_returns_Task_kind()
    {
        var source = """
            using System.Threading.Tasks;
            namespace Sample;
            public class UserRepository { public Task M() => Task.CompletedTask; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Task, shape.Kind);
        Assert.Equal(string.Empty, shape.ElementType);
        Assert.True(shape.IsAsync);
        Assert.False(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void Int_returns_Scalar_kind()
    {
        var source = """
            namespace Sample;
            public class UserRepository { public int M() => 0; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Scalar, shape.Kind);
        Assert.Equal("int", shape.ElementType);
        Assert.False(shape.IsAsync);
        Assert.False(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void NullableInt_returns_Scalar_with_IsNullable_true()
    {
        var source = """
            namespace Sample;
            public class UserRepository { public int? M() => 0; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Scalar, shape.Kind);
        Assert.Equal("int", shape.ElementType);
        Assert.False(shape.IsAsync);
        Assert.True(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void TaskOfInt_returns_Scalar_async()
    {
        var source = """
            using System.Threading.Tasks;
            namespace Sample;
            public class UserRepository { public Task<int> M() => Task.FromResult(0); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Scalar, shape.Kind);
        Assert.Equal("int", shape.ElementType);
        Assert.True(shape.IsAsync);
        Assert.False(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void NonNullable_string_returns_Scalar_not_nullable()
    {
        var source = """
            namespace Sample;
            public class UserRepository { public string M() => ""; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Scalar, shape.Kind);
        Assert.Equal("string", shape.ElementType);
        Assert.False(shape.IsAsync);
        Assert.False(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void Nullable_string_returns_Scalar_nullable()
    {
        var source = """
            namespace Sample;
            public class UserRepository { public string? M() => null; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Scalar, shape.Kind);
        Assert.Equal("string", shape.ElementType);
        Assert.True(shape.IsNullable);
    }

    [Fact]
    public void POCO_returns_SingleEntity_with_fully_qualified_type()
    {
        var source = """
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public User M() => new User(); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.SingleEntity, shape.Kind);
        Assert.Equal("Sample.User", shape.ElementType);
        Assert.False(shape.IsAsync);
        Assert.False(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void Nullable_POCO_returns_SingleEntity_nullable()
    {
        var source = """
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public User? M() => null; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.SingleEntity, shape.Kind);
        Assert.Equal("Sample.User", shape.ElementType);
        Assert.False(shape.IsAsync);
        Assert.True(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void TaskOfNullablePOCO_returns_SingleEntity_async_nullable()
    {
        var source = """
            using System.Threading.Tasks;
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public Task<User?> M() => Task.FromResult<User?>(null); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.SingleEntity, shape.Kind);
        Assert.Equal("Sample.User", shape.ElementType);
        Assert.True(shape.IsAsync);
        Assert.True(shape.IsNullable);
        Assert.False(shape.IsCollection);
    }

    [Fact]
    public void ListOfPOCO_returns_Collection()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public List<User> M() => new(); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Collection, shape.Kind);
        Assert.Equal("Sample.User", shape.ElementType);
        Assert.False(shape.IsAsync);
        Assert.False(shape.IsNullable);
        Assert.True(shape.IsCollection);
    }

    [Fact]
    public void IEnumerableOfPOCO_returns_Collection()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public IEnumerable<User> M() => new List<User>(); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Collection, shape.Kind);
        Assert.Equal("Sample.User", shape.ElementType);
        Assert.False(shape.IsAsync);
        Assert.True(shape.IsCollection);
    }

    [Fact]
    public void IReadOnlyListOfPOCO_returns_Collection()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public IReadOnlyList<User> M() => new List<User>(); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Collection, shape.Kind);
        Assert.Equal("Sample.User", shape.ElementType);
        Assert.True(shape.IsCollection);
    }

    [Fact]
    public void TaskOfListOfPOCO_returns_Collection_async()
    {
        var source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public Task<List<User>> M() => Task.FromResult(new List<User>()); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Collection, shape.Kind);
        Assert.Equal("Sample.User", shape.ElementType);
        Assert.True(shape.IsAsync);
        Assert.True(shape.IsCollection);
    }

    [Fact]
    public void IAsyncEnumerableOfPOCO_returns_AsyncEnumerable()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public IAsyncEnumerable<User> M() => null!; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.AsyncEnumerable, shape.Kind);
        Assert.Equal("Sample.User", shape.ElementType);
        Assert.True(shape.IsAsync);
        Assert.True(shape.IsCollection);
    }

    [Fact]
    public void UserArray_returns_Unknown()
    {
        var source = """
            namespace Sample;
            public class User { public int Id { get; set; } }
            public class UserRepository { public User[] M() => System.Array.Empty<User>(); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Unknown, shape.Kind);
        Assert.Equal("Sample.User[]", shape.ElementType);
    }

    [Fact]
    public void Generic_unrelated_type_returns_Unknown()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class UserRepository { public Dictionary<int, string> M() => new(); }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.Unknown, shape.Kind);
    }

    // v3.2 PR#14: MultipleResultSetTuple

    [Fact]
    public void Tuple_of_two_IReadOnlyLists_returns_MultipleResultSetTuple()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class A { public int Id { get; set; } }
            public class B { public int Id { get; set; } }
            public class UserRepository { public (IReadOnlyList<A>, IReadOnlyList<B>) M() => default!; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.MultipleResultSetTuple, shape.Kind);
        Assert.False(shape.IsAsync);
        Assert.True(shape.IsCollection);
        Assert.Equal(2, shape.MultipleResultSetElementTypes.Length);
        Assert.Equal("Sample.A", shape.MultipleResultSetElementTypes[0]);
        Assert.Equal("Sample.B", shape.MultipleResultSetElementTypes[1]);
    }

    [Fact]
    public void Task_of_tuple_of_two_IReadOnlyLists_returns_MultipleResultSetTuple_async()
    {
        var source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            namespace Sample;
            public class A { public int Id { get; set; } }
            public class B { public int Id { get; set; } }
            public class UserRepository { public Task<(IReadOnlyList<A>, IReadOnlyList<B>)> M() => null!; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.MultipleResultSetTuple, shape.Kind);
        Assert.True(shape.IsAsync);
        Assert.Equal(2, shape.MultipleResultSetElementTypes.Length);
    }

    [Fact]
    public void Tuple_of_four_IReadOnlyLists_returns_MultipleResultSetTuple_with_four_elements()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class A { public int Id { get; set; } }
            public class B { public int Id { get; set; } }
            public class C { public int Id { get; set; } }
            public class D { public int Id { get; set; } }
            public class UserRepository { public (IReadOnlyList<A>, IReadOnlyList<B>, IReadOnlyList<C>, IReadOnlyList<D>) M() => default!; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.MultipleResultSetTuple, shape.Kind);
        Assert.Equal(4, shape.MultipleResultSetElementTypes.Length);
        Assert.Equal("Sample.D", shape.MultipleResultSetElementTypes[3]);
    }

    [Fact]
    public void Tuple_of_eight_IReadOnlyLists_returns_MultipleResultSetTuple_with_eight_elements()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class A { public int Id { get; set; } }
            public class UserRepository
            {
                public (IReadOnlyList<A>, IReadOnlyList<A>, IReadOnlyList<A>, IReadOnlyList<A>,
                        IReadOnlyList<A>, IReadOnlyList<A>, IReadOnlyList<A>, IReadOnlyList<A>) M() => default!;
            }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal(ReturnShapeKind.MultipleResultSetTuple, shape.Kind);
        Assert.Equal(8, shape.MultipleResultSetElementTypes.Length);
    }

    [Fact]
    public void Tuple_with_non_IReadOnlyList_element_falls_through_to_Unknown()
    {
        var source = """
            using System.Collections.Generic;
            namespace Sample;
            public class A { public int Id { get; set; } }
            public class UserRepository { public (IReadOnlyList<A>, int) M() => default!; }
            """;
        var (rt, comp) = GetReturnType(source);

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        // Tuple matched but element rule failed → fallback to Unknown (not MultipleResultSetTuple)
        Assert.NotEqual(ReturnShapeKind.MultipleResultSetTuple, shape.Kind);
    }

    [Fact]
    public void ElementType_does_not_include_global_prefix()
    {
        var source = """
            namespace Sample.Nested;
            public class User { public int Id { get; set; } }
            public class UserRepository { public User M() => new User(); }
            """;
        var (rt, comp) = GetReturnType(source, typeMetadataName: "Sample.Nested.UserRepository");

        var shape = ReturnShapeAnalyzer.Analyze(rt, comp);

        Assert.Equal("Sample.Nested.User", shape.ElementType);
        Assert.DoesNotContain("global::", shape.ElementType);
    }
}
