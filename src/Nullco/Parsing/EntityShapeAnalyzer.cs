using Microsoft.CodeAnalysis;
using Nullco.Models;
using Nullco.Naming;
using System.Collections.Generic;
using System.Linq;

namespace Nullco.Parsing;

internal static class EntityShapeAnalyzer
{
    private static readonly SymbolDisplayFormat FullyQualifiedNoGlobal = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    public static EntityShapeModel Analyze(ITypeSymbol entityType, Compilation compilation)
    {
        var typeFullName = entityType.WithNullableAnnotation(NullableAnnotation.NotAnnotated)
            .ToDisplayString(FullyQualifiedNoGlobal);

        if (entityType is not INamedTypeSymbol named)
        {
            return new EntityShapeModel(typeFullName, EntityConstructionMode.InitProperties, EquatableArray<EntityColumnBinding>.Empty);
        }

        // 1) positional record: primary constructor parameters drive columns
        if (named.IsRecord && TryGetPositionalRecord(named, out var primaryCtor))
        {
            var columns = primaryCtor!.Parameters
                .Select(static p => new EntityColumnBinding(
                    ColumnName: NamingConvention.ToSnakeCase(p.Name.Length > 0 ? char.ToUpperInvariant(p.Name[0]) + p.Name.Substring(1) : p.Name),
                    MemberName: p.Name.Length > 0 ? char.ToUpperInvariant(p.Name[0]) + p.Name.Substring(1) : p.Name,
                    MemberTypeFullName: FormatType(p.Type),
                    IsNullable: IsNullableMember(p.Type)))
                .ToArray();
            return new EntityShapeModel(typeFullName, EntityConstructionMode.PositionalRecord, new EquatableArray<EntityColumnBinding>(columns));
        }

        var properties = named.GetMembers()
            .OfType<IPropertySymbol>()
            .Where(static p => !p.IsStatic && !p.IsImplicitlyDeclared && p.DeclaredAccessibility == Accessibility.Public)
            .Where(static p => p.SetMethod is { DeclaredAccessibility: Accessibility.Public }
                              || p.GetMethod is { DeclaredAccessibility: Accessibility.Public })
            .ToList();

        // 2) ctor + props: explicit ctor whose parameters all map to existing public properties (or extra props are settable)
        if (TryGetExplicitCtor(named, properties, out var ctor))
        {
            var ctorParamNames = new HashSet<string>(ctor!.Parameters.Select(p => p.Name), System.StringComparer.OrdinalIgnoreCase);
            var ordered = new List<IPropertySymbol>();
            foreach (var param in ctor.Parameters)
            {
                var match = properties.FirstOrDefault(p => string.Equals(p.Name, param.Name, System.StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    ordered.Add(match);
                }
            }
            foreach (var p in properties)
            {
                if (!ctorParamNames.Contains(p.Name))
                {
                    ordered.Add(p);
                }
            }

            var columns = ordered
                .Select(static p => new EntityColumnBinding(
                    ColumnName: NamingConvention.ToSnakeCase(p.Name),
                    MemberName: p.Name,
                    MemberTypeFullName: FormatType(p.Type),
                    IsNullable: IsNullableMember(p.Type)))
                .ToArray();
            return new EntityShapeModel(typeFullName, EntityConstructionMode.CtorAndProps, new EquatableArray<EntityColumnBinding>(columns));
        }

        // 3) init/set properties: parameterless ctor (or implicit), all init/set
        {
            var columns = properties
                .Where(static p => p.SetMethod is { DeclaredAccessibility: Accessibility.Public })
                .Select(static p => new EntityColumnBinding(
                    ColumnName: NamingConvention.ToSnakeCase(p.Name),
                    MemberName: p.Name,
                    MemberTypeFullName: FormatType(p.Type),
                    IsNullable: IsNullableMember(p.Type)))
                .ToArray();
            return new EntityShapeModel(typeFullName, EntityConstructionMode.InitProperties, new EquatableArray<EntityColumnBinding>(columns));
        }
    }

    private static bool TryGetPositionalRecord(INamedTypeSymbol type, out IMethodSymbol? primaryCtor)
    {
        primaryCtor = null;
        if (!type.IsRecord)
        {
            return false;
        }

        // record の primary ctor は declaring syntax から判定するのが確実だが、 ここでは
        // 「ctor の各パラメータと同名の public property が自動生成されている」ことで判定
        foreach (var ctor in type.InstanceConstructors)
        {
            if (ctor.Parameters.Length == 0)
            {
                continue;
            }
            var allParamsHaveProperty = ctor.Parameters.All(p =>
                type.GetMembers().OfType<IPropertySymbol>().Any(prop =>
                    string.Equals(prop.Name, p.Name, System.StringComparison.OrdinalIgnoreCase)));
            if (allParamsHaveProperty)
            {
                primaryCtor = ctor;
                return true;
            }
        }
        return false;
    }

    private static bool TryGetExplicitCtor(INamedTypeSymbol type, IReadOnlyList<IPropertySymbol> properties, out IMethodSymbol? ctor)
    {
        ctor = null;
        var publicCtors = type.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length > 0 && !c.IsImplicitlyDeclared)
            .ToList();
        if (publicCtors.Count == 0)
        {
            return false;
        }

        // 最大パラメータ数の ctor を採用 (大は小を兼ねる)
        var best = publicCtors.OrderByDescending(c => c.Parameters.Length).First();

        // 全 ctor パラメータが既存プロパティと名前一致するなら CtorAndProps とみなす
        var allMatch = best.Parameters.All(p =>
            properties.Any(prop => string.Equals(prop.Name, p.Name, System.StringComparison.OrdinalIgnoreCase)));
        if (!allMatch)
        {
            return false;
        }
        ctor = best;
        return true;
    }

    private static bool IsNullableMember(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return true;
        }
        return type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType;
    }

    private static string FormatType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
    }
}
