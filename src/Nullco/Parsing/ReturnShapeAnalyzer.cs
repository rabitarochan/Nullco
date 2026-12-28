using Microsoft.CodeAnalysis;
using Nullco.Models;

namespace Nullco.Parsing;

internal static class ReturnShapeAnalyzer
{
    private const string TaskMetadataName = "System.Threading.Tasks.Task";
    private const string TaskOfTMetadataName = "System.Threading.Tasks.Task`1";
    private const string ValueTaskMetadataName = "System.Threading.Tasks.ValueTask";
    private const string ValueTaskOfTMetadataName = "System.Threading.Tasks.ValueTask`1";
    private const string AsyncEnumerableOfTMetadataName = "System.Collections.Generic.IAsyncEnumerable`1";
    private const string PageOfTMetadataName = "Nullco.Abstractions.Page`1";

    private static readonly SymbolDisplayFormat FullyQualifiedNoGlobal = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    public static ReturnShape Analyze(ITypeSymbol returnType, Compilation compilation)
    {
        // void
        if (returnType.SpecialType == SpecialType.System_Void)
        {
            return new ReturnShape(ReturnShapeKind.Void, string.Empty, IsAsync: false, IsNullable: false, IsCollection: false);
        }

        // Task / ValueTask (non-generic)
        if (IsNonGenericTaskLike(returnType, compilation))
        {
            return new ReturnShape(ReturnShapeKind.Task, string.Empty, IsAsync: true, IsNullable: false, IsCollection: false);
        }

        // Task<T> / ValueTask<T> → unwrap and recurse with IsAsync overlay
        if (TryUnwrapTaskLike(returnType, compilation, out var inner))
        {
            var innerShape = Analyze(inner!, compilation);
            return innerShape with { IsAsync = true };
        }

        // v3.2 PR#14: 複数 result set Tuple (System.ValueTuple<...>) → MultipleResultSetTuple
        // 2-8 要素まで、 各要素が IReadOnlyList<T> である場合のみ検出。
        if (TryUnwrapMultipleResultSetTuple(returnType, out var tupleElementTypes))
        {
            return new ReturnShape(
                ReturnShapeKind.MultipleResultSetTuple,
                ElementType: string.Empty,
                IsAsync: false,
                IsNullable: false,
                IsCollection: true,
                MultipleResultSetElementTypes: new EquatableArray<string>(tupleElementTypes!));
        }

        // Nullco.Abstractions.Page<T>
        if (TryUnwrapPage(returnType, compilation, out var pageElement))
        {
            return new ReturnShape(
                ReturnShapeKind.PageOfEntity,
                FormatType(pageElement!),
                IsAsync: false,
                IsNullable: false,
                IsCollection: true);
        }

        // IAsyncEnumerable<T>
        if (TryUnwrapAsyncEnumerable(returnType, compilation, out var asyncElement))
        {
            return new ReturnShape(
                ReturnShapeKind.AsyncEnumerable,
                FormatType(asyncElement!),
                IsAsync: true,
                IsNullable: false,
                IsCollection: true);
        }

        // Collection (List<T> / IEnumerable<T> / IReadOnlyList<T> など)
        if (TryUnwrapSupportedCollection(returnType, out var collectionElement))
        {
            return new ReturnShape(
                ReturnShapeKind.Collection,
                FormatType(collectionElement!),
                IsAsync: false,
                IsNullable: false,
                IsCollection: true);
        }

        // Nullable<T> for value types → Scalar with IsNullable
        if (returnType is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            var underlying = named.TypeArguments[0];
            var scalar = ClassifyNonWrappedType(underlying);
            return scalar with { IsNullable = true };
        }

        return ClassifyNonWrappedType(returnType);
    }

    private static ReturnShape ClassifyNonWrappedType(ITypeSymbol type)
    {
        var isNullable = type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType;

        if (IsScalarType(type))
        {
            return new ReturnShape(
                ReturnShapeKind.Scalar,
                FormatType(type),
                IsAsync: false,
                IsNullable: isNullable,
                IsCollection: false) with
            {
                EnumUnderlyingTypeFullName = type is INamedTypeSymbol { EnumUnderlyingType: { } underlying } ? FormatType(underlying) : null,
            };
        }

        if (type is INamedTypeSymbol named && !IsInSystemCollectionsGeneric(named) && (type.TypeKind == TypeKind.Class || ProjectionInterfaceAnalyzer.IsCandidate(named)))
        {
            return new ReturnShape(
                ReturnShapeKind.SingleEntity,
                FormatType(type),
                IsAsync: false,
                IsNullable: isNullable,
                IsCollection: false) with
            {
                RequiresRow = type.NullableAnnotation == NullableAnnotation.NotAnnotated,
            };
        }

        return new ReturnShape(
            ReturnShapeKind.Unknown,
            FormatType(type),
            IsAsync: false,
            IsNullable: isNullable,
            IsCollection: false);
    }

    /// <summary>列を持つ型ではなく、 1 つの列の値として読む型か。</summary>
    internal static bool IsScalarType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }
        if (type.SpecialType == SpecialType.System_String || type.TypeKind == TypeKind.Enum
            || type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }
            || FormatType(type) is "System.Guid" or "System.DateTimeOffset" or "System.DateOnly" or "System.TimeOnly" or "System.TimeSpan")
        {
            return true;
        }
        // SpecialType.System_Object などは entity 側に倒れたほうが副作用が小さいので除外
        return type.SpecialType switch
        {
            SpecialType.System_Boolean or
            SpecialType.System_Char or
            SpecialType.System_SByte or
            SpecialType.System_Byte or
            SpecialType.System_Int16 or
            SpecialType.System_UInt16 or
            SpecialType.System_Int32 or
            SpecialType.System_UInt32 or
            SpecialType.System_Int64 or
            SpecialType.System_UInt64 or
            SpecialType.System_Decimal or
            SpecialType.System_Single or
            SpecialType.System_Double or
            SpecialType.System_DateTime => true,
            _ => false,
        };
    }

    private static bool IsNonGenericTaskLike(ITypeSymbol type, Compilation compilation)
    {
        if (type is not INamedTypeSymbol named || named.IsGenericType)
        {
            return false;
        }

        var task = compilation.GetTypeByMetadataName(TaskMetadataName);
        if (task is not null && SymbolEqualityComparer.Default.Equals(named, task))
        {
            return true;
        }
        var valueTask = compilation.GetTypeByMetadataName(ValueTaskMetadataName);
        if (valueTask is not null && SymbolEqualityComparer.Default.Equals(named, valueTask))
        {
            return true;
        }
        return false;
    }

    private static bool TryUnwrapTaskLike(ITypeSymbol type, Compilation compilation, out ITypeSymbol? inner)
    {
        inner = null;
        if (type is not INamedTypeSymbol named || !named.IsGenericType)
        {
            return false;
        }

        var taskT = compilation.GetTypeByMetadataName(TaskOfTMetadataName);
        var valueTaskT = compilation.GetTypeByMetadataName(ValueTaskOfTMetadataName);
        var def = named.OriginalDefinition;

        if ((taskT is not null && SymbolEqualityComparer.Default.Equals(def, taskT))
            || (valueTaskT is not null && SymbolEqualityComparer.Default.Equals(def, valueTaskT)))
        {
            inner = named.TypeArguments[0];
            return true;
        }
        return false;
    }

    private static bool TryUnwrapPage(ITypeSymbol type, Compilation compilation, out ITypeSymbol? element)
    {
        element = null;
        if (type is not INamedTypeSymbol named || !named.IsGenericType)
        {
            return false;
        }
        var page = compilation.GetTypeByMetadataName(PageOfTMetadataName);
        if (page is null)
        {
            return false;
        }
        if (SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, page))
        {
            element = named.TypeArguments[0];
            return true;
        }
        return false;
    }

    private static bool TryUnwrapAsyncEnumerable(ITypeSymbol type, Compilation compilation, out ITypeSymbol? element)
    {
        element = null;
        if (type is not INamedTypeSymbol named || !named.IsGenericType)
        {
            return false;
        }
        var iae = compilation.GetTypeByMetadataName(AsyncEnumerableOfTMetadataName);
        if (iae is null)
        {
            return false;
        }
        if (SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, iae))
        {
            element = named.TypeArguments[0];
            return true;
        }
        return false;
    }

    /// <summary>
    /// v3.2 PR#14: System.ValueTuple&lt;T1,...,Tn&gt; (2-8 要素) を検出し、 各要素が
    /// IReadOnlyList&lt;T&gt; なら要素の T 列を返す。 IReadOnlyList&lt;T&gt; 以外が混じる場合 / 1 要素 /
    /// 9 要素以上は対応外として false を返す。
    /// </summary>
    private static bool TryUnwrapMultipleResultSetTuple(ITypeSymbol type, out string[]? elementTypes)
    {
        elementTypes = null;
        if (type is not INamedTypeSymbol named || !named.IsGenericType || !named.IsTupleType)
        {
            return false;
        }
        var fields = named.TupleElements;
        if (fields.Length < 2 || fields.Length > 8)
        {
            return false;
        }
        var results = new string[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            if (!TryGetReadOnlyListElement(fields[i].Type, out var elem))
            {
                return false;
            }
            results[i] = FormatType(elem!);
        }
        elementTypes = results;
        return true;
    }

    /// <summary>
    /// v3.2 PR#14: IReadOnlyList&lt;T&gt; (および互換 List&lt;T&gt; / IReadOnlyCollection&lt;T&gt;) の要素型を取り出す。
    /// MultipleResultSetTuple 専用ヘルパー。 v3.2 仕様では IReadOnlyList&lt;T&gt; のみ正式サポートだが、
    /// 互換性のため List&lt;T&gt; / IReadOnlyCollection&lt;T&gt; / IList&lt;T&gt; / ICollection&lt;T&gt; / IEnumerable&lt;T&gt; も許容する。
    /// </summary>
    private static bool TryGetReadOnlyListElement(ITypeSymbol type, out ITypeSymbol? element)
    {
        element = null;
        if (type is not INamedTypeSymbol named || !named.IsGenericType || named.TypeArguments.Length != 1)
        {
            return false;
        }
        var defName = named.OriginalDefinition.ToDisplayString();
        switch (defName)
        {
            case "System.Collections.Generic.IReadOnlyList<T>":
            case "System.Collections.Generic.List<T>":
            case "System.Collections.Generic.IList<T>":
            case "System.Collections.Generic.IReadOnlyCollection<T>":
            case "System.Collections.Generic.ICollection<T>":
            case "System.Collections.Generic.IEnumerable<T>":
                element = named.TypeArguments[0];
                return true;
            default:
                return false;
        }
    }

    private static bool TryUnwrapSupportedCollection(ITypeSymbol type, out ITypeSymbol? element)
    {
        element = null;
        if (type is not INamedTypeSymbol named || !named.IsGenericType || named.TypeArguments.Length != 1)
        {
            return false;
        }

        var def = named.OriginalDefinition;
        var defName = def.ToDisplayString();

        // 単一型引数で System.Collections.Generic 配下の代表的なものだけ許可
        switch (defName)
        {
            case "System.Collections.Generic.List<T>":
            case "System.Collections.Generic.IList<T>":
            case "System.Collections.Generic.IEnumerable<T>":
            case "System.Collections.Generic.IReadOnlyList<T>":
            case "System.Collections.Generic.IReadOnlyCollection<T>":
            case "System.Collections.Generic.ICollection<T>":
                element = named.TypeArguments[0];
                return true;
            default:
                return false;
        }
    }

    private static bool IsInSystemCollectionsGeneric(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString();
        return ns == "System.Collections.Generic";
    }

    private static string FormatType(ITypeSymbol type)
    {
        // NullableAnnotation や Nullable<T> の "?" を出さない (Kind+IsNullable で表現するため)
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
    }
}
