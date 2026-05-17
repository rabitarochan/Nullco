using Microsoft.CodeAnalysis;
using Nullco.Models;
using System.Collections.Generic;

namespace Nullco.Parsing;

/// <summary>
/// Nullco v3.0 (D-5): MetadataReference 探索基盤を 1 箇所に集約するスキャナ。
/// <list type="bullet">
///   <item><see cref="global::Nullco.Abstractions.INullcoTypeHandler{T}"/> 実装型を発見</item>
/// </list>
/// 出力は <see cref="EquatableArray{T}"/> で構成された <see cref="MetadataScanResult"/>。
/// ISymbol/SyntaxNode を一切含めず、 transform 出力の cache 健全性を保つ。
/// 走査は transform pipeline で 1 回だけ実行する想定 (N-4 と同じ原則)。
/// </summary>
internal static class MetadataReferenceScanner
{
    public const string TypeHandlerMetadataName = "Nullco.Abstractions.INullcoTypeHandler`1";

    public static MetadataScanResult Scan(Compilation compilation)
    {
        var typeHandlerInterface = compilation.GetTypeByMetadataName(TypeHandlerMetadataName);

        if (typeHandlerInterface is null)
        {
            return MetadataScanResult.Empty;
        }

        var handlers = new List<TypeHandlerInfo>();

        // 現在の compilation 内の型を探索
        ScanAssembly(compilation.Assembly, typeHandlerInterface, handlers);

        // 参照アセンブリ内の型も探索 (ライブラリで定義されたハンドラを発見)
        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol asm)
            {
                ScanAssembly(asm, typeHandlerInterface, handlers);
            }
        }

        return new MetadataScanResult(
            handlers.Count == 0 ? EquatableArray<TypeHandlerInfo>.Empty : new EquatableArray<TypeHandlerInfo>(handlers.ToArray()));
    }

    private static void ScanAssembly(
        IAssemblySymbol assembly,
        INamedTypeSymbol typeHandlerInterface,
        List<TypeHandlerInfo> handlers)
    {
        foreach (var type in GetTypesAcrossNamespaces(assembly.GlobalNamespace))
        {
            // 候補条件: public, non-abstract, non-static, public パラメータレス ctor 必須
            if (!IsCandidate(type))
            {
                continue;
            }

            var handlerImpl = FindHandlerInterfaceImpl(type, typeHandlerInterface);
            if (handlerImpl is not null)
            {
                handlers.Add(new TypeHandlerInfo(
                    HandlerTypeFullName: ToFullName(type),
                    TargetTypeFullName: ToFullName(handlerImpl.TypeArguments[0])));
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> GetTypesAcrossNamespaces(INamespaceSymbol ns)
    {
        foreach (var member in ns.GetMembers())
        {
            switch (member)
            {
                case INamespaceSymbol childNs:
                    foreach (var t in GetTypesAcrossNamespaces(childNs))
                    {
                        yield return t;
                    }
                    break;
                case INamedTypeSymbol type:
                    yield return type;
                    foreach (var nested in GetNestedTypes(type))
                    {
                        yield return nested;
                    }
                    break;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> GetNestedTypes(INamedTypeSymbol type)
    {
        foreach (var member in type.GetTypeMembers())
        {
            yield return member;
            foreach (var nested in GetNestedTypes(member))
            {
                yield return nested;
            }
        }
    }

    private static bool IsCandidate(INamedTypeSymbol type)
    {
        // public, non-abstract, non-static, 参照可能 (TypeKind: Class)
        if (type.DeclaredAccessibility != Accessibility.Public)
        {
            return false;
        }
        if (type.IsAbstract || type.IsStatic)
        {
            return false;
        }
        if (type.TypeKind != TypeKind.Class && type.TypeKind != TypeKind.Struct)
        {
            return false;
        }
        // ネストされた型は親の accessibility も public でなければ外部から見えない
        var parent = type.ContainingType;
        while (parent is not null)
        {
            if (parent.DeclaredAccessibility != Accessibility.Public)
            {
                return false;
            }
            parent = parent.ContainingType;
        }
        return HasPublicParameterlessCtor(type);
    }

    private static bool HasPublicParameterlessCtor(INamedTypeSymbol type)
    {
        // struct は自動的に parameterless ctor を持つ (Roslyn 仕様: InstanceConstructors に明示されないこともある)
        if (type.TypeKind == TypeKind.Struct)
        {
            // struct で explicit ctor が宣言されていてかつ default ctor が無いケースは無いと判断
            return true;
        }

        var ctors = type.InstanceConstructors;
        if (ctors.IsDefaultOrEmpty)
        {
            // 暗黙の default ctor (record / class で ctor 未宣言時) の場合はここに来る可能性低い
            return true;
        }
        foreach (var ctor in ctors)
        {
            if (ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.IsDefaultOrEmpty)
            {
                return true;
            }
        }
        return false;
    }

    private static INamedTypeSymbol? FindHandlerInterfaceImpl(INamedTypeSymbol type, INamedTypeSymbol typeHandlerInterface)
    {
        foreach (var iface in type.AllInterfaces)
        {
            if (iface.IsGenericType
                && SymbolEqualityComparer.Default.Equals(iface.ConstructedFrom, typeHandlerInterface))
            {
                return iface;
            }
        }
        return null;
    }

    private static string ToFullName(ISymbol symbol)
    {
        // Generator 出力で使う `global::` 接頭辞を付けない素の fully-qualified 名 (cache 健全性のため string のみ)
        return symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
    }
}

/// <summary>
/// Nullco v3.0 (D-5): TypeHandler 発見結果。 string のみで構成されており EquatableArray に格納可能。
/// </summary>
internal readonly record struct TypeHandlerInfo(string HandlerTypeFullName, string TargetTypeFullName);

/// <summary>
/// Nullco v3.0 (D-5): スキャナの出力モデル。 transform pipeline 内で 1 回だけ作られる。
/// </summary>
internal readonly record struct MetadataScanResult(
    EquatableArray<TypeHandlerInfo> TypeHandlers)
{
    public static MetadataScanResult Empty { get; } = new(
        EquatableArray<TypeHandlerInfo>.Empty);
}
