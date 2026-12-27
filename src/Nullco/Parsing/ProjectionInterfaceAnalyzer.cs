using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Nullco.Aggregates;
using Nullco.Models;

namespace Nullco.Parsing;

/// <summary>projection に使う interface から、 値を読む必要のあるプロパティを取り出す。</summary>
internal static class ProjectionInterfaceAnalyzer
{
    /// <summary>record が自分で持つため、 プロパティ名に使えない名前。</summary>
    private static readonly HashSet<string> RecordMembers = new(System.StringComparer.Ordinal)
    {
        "Clone", "Deconstruct", "EqualityContract", "Equals", "Finalize", "GetHashCode", "GetType", "MemberwiseClone", "PrintMembers", "ReferenceEquals", "ToString",
    };

    /// <summary><c>IDictionary</c> などの標準の interface は、 projection とみなさない。</summary>
    public static bool IsCandidate(INamedTypeSymbol type)
        => type.TypeKind == TypeKind.Interface
            && type.ContainingNamespace?.ToDisplayString() is var ns
            && ns != "System" && ns?.StartsWith("System.", System.StringComparison.Ordinal) != true;

    /// <summary>
    /// 継承元の interface を先頭に、 宣言順で返す。 実装を持つメンバーは C# がそのまま呼び出すため含めない。
    /// 実装できない interface なら <c>null</c> を返し、 <paramref name="failure"/> に理由を入れる。
    /// </summary>
    public static List<IPropertySymbol>? GetProperties(INamedTypeSymbol type, out string? failure)
    {
        if (!IsCandidate(type))
        {
            failure = "'" + type.ToDisplayString() + "' is not a projection interface";
            return null;
        }

        var hierarchy = type.AllInterfaces.Reverse().Concat(new[] { type }).ToList();
        // 派生した interface が、 継承元のメンバーに後から実装を与えることもある
        var implemented = new HashSet<ISymbol>(hierarchy.SelectMany(static i => i.GetMembers()).SelectMany(ExplicitImplementations), SymbolEqualityComparer.Default);
        var result = new List<IPropertySymbol>();
        foreach (var member in hierarchy.SelectMany(static i => i.GetMembers()))
        {
            if (!member.IsAbstract || member is ITypeSymbol || member is IMethodSymbol { AssociatedSymbol: not null } || implemented.Contains(member))
            {
                continue;
            }
            var name = member.ContainingType.Name + "." + member.Name;
            if (member is not IPropertySymbol { IsIndexer: false, IsStatic: false, GetMethod: not null, SetMethod: null, RefKind: RefKind.None, DeclaredAccessibility: Accessibility.Public } property)
            {
                failure = "'" + name + "' must be a public property with only a getter, or have an implementation in the interface";
                return null;
            }
            if (RecordMembers.Contains(property.Name))
            {
                failure = "'" + name + "' uses a name reserved by the generated record";
                return null;
            }
            var existing = result.FirstOrDefault(p => p.Name == property.Name);
            if (existing is null)
            {
                result.Add(property);
            }
            else if (!SymbolEqualityComparer.Default.Equals(existing.Type, property.Type))
            {
                failure = "'" + name + "' has a different type from '" + existing.ContainingType.Name + "." + existing.Name + "'";
                return null;
            }
        }
        failure = result.Count == 0 ? "'" + type.Name + "' has no properties to read" : null;
        return failure is null ? result : null;
    }

    public static ProjectionImplementationModel CreateImplementation(INamedTypeSymbol type, IEnumerable<IPropertySymbol> properties)
        => new(
            AggregateSymbols.Display(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)),
            ImplementationName(type.Name),
            new EquatableArray<ProjectionPropertyModel>(properties
                .Select(static p => new ProjectionPropertyModel(AggregateSymbols.Display(p.Type), p.Name))
                .ToArray()));

    /// <summary><c>IOrderView</c> なら <c>OrderViewProjection</c>。 property や集約の型名と重ならないよう、 接尾辞を付ける。</summary>
    private static string ImplementationName(string interfaceName)
        => (interfaceName.Length > 1 && interfaceName[0] == 'I' && char.IsUpper(interfaceName[1]) ? interfaceName.Substring(1) : interfaceName) + "Projection";

    private static IEnumerable<ISymbol> ExplicitImplementations(ISymbol member) => member switch
    {
        IPropertySymbol property => property.ExplicitInterfaceImplementations,
        IMethodSymbol method => method.ExplicitInterfaceImplementations,
        IEventSymbol e => e.ExplicitInterfaceImplementations,
        _ => Enumerable.Empty<ISymbol>(),
    };
}
