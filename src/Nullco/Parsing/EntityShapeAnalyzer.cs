using Microsoft.CodeAnalysis;
using Nullco.Models;
using Nullco.Naming;
using System.Collections.Generic;
using System.Linq;

namespace Nullco.Parsing;

internal static class EntityShapeAnalyzer
{
    private const string NullcoColumnAttributeMetadataName = "Nullco.NullcoColumnAttribute";
    private const string NullcoTransientAttributeMetadataName = "Nullco.NullcoTransientAttribute";
    private const string NullcoTableAttributeMetadataName = "Nullco.NullcoTableAttribute";

    private static readonly SymbolDisplayFormat FullyQualifiedNoGlobal = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    public static EntityShapeModel Analyze(ITypeSymbol entityType, Compilation compilation, NamingConventionKind namingKind = NamingConventionKind.SnakeCase)
    {
        var typeFullName = entityType.WithNullableAnnotation(NullableAnnotation.NotAnnotated)
            .ToDisplayString(FullyQualifiedNoGlobal);

        if (ReturnShapeAnalyzer.IsScalarType(entityType))
        {
            var value = new EntityColumnBinding(string.Empty, "Value", FormatType(entityType), IsNullableMember(entityType),
                IsEnum: IsEnumType(entityType), EnumUnderlyingTypeFullName: GetEnumUnderlyingTypeName(entityType));
            return new EntityShapeModel(value.MemberTypeFullName, EntityConstructionMode.SingleValue, new EquatableArray<EntityColumnBinding>([value]));
        }

        if (entityType is not INamedTypeSymbol named)
        {
            return new EntityShapeModel(typeFullName, EntityConstructionMode.InitProperties, EquatableArray<EntityColumnBinding>.Empty, TableName: null);
        }

        if (named.TypeKind == TypeKind.Interface)
        {
            // 実装できない interface の診断は QueryMethodParser が出す
            var readable = ProjectionInterfaceAnalyzer.GetProperties(named, out _) ?? new List<IPropertySymbol>();
            return new EntityShapeModel(
                typeFullName,
                EntityConstructionMode.PositionalRecord,
                new EquatableArray<EntityColumnBinding>(readable.Select(p => ToColumn(p, namingKind, p.Name)).ToArray()),
                Implementation: readable.Count == 0 ? null : ProjectionInterfaceAnalyzer.CreateImplementation(named, readable));
        }

        var tableName = TryGetExplicitTableName(named);

        // 1) positional record: primary constructor parameters drive columns
        if (named.IsRecord && TryGetPositionalRecord(named, out var primaryCtor))
        {
            var allProps = InheritedProperties.Get(named);
            var columns = primaryCtor!.Parameters
                .Select(p =>
                {
                    var memberName = p.Name.Length > 0 ? char.ToUpperInvariant(p.Name[0]) + p.Name.Substring(1) : p.Name;
                    var matchingProp = allProps.FirstOrDefault(prop => string.Equals(prop.Name, memberName, System.StringComparison.Ordinal));
                    var explicitColumn = TryGetExplicitColumnName(p) ?? (matchingProp is null ? null : TryGetExplicitColumnName(matchingProp));
                    return new EntityColumnBinding(
                        ColumnName: explicitColumn ?? NamingConvention.Convert(namingKind, memberName),
                        MemberName: memberName,
                        MemberTypeFullName: FormatType(p.Type),
                        IsNullable: IsNullableMember(p.Type),
                        ExplicitColumnName: explicitColumn,
                        IsEnum: IsEnumType(p.Type),
                        EnumUnderlyingTypeFullName: GetEnumUnderlyingTypeName(p.Type),
                        ConstructorParameterName: p.Name);
                })
                .ToList();
            var constructorColumns = columns.Count;
            var constructorMembers = new HashSet<string>(primaryCtor.Parameters.Select(static p => p.Name), System.StringComparer.OrdinalIgnoreCase);
            // 本体に書いた property も読む。 子の一覧などの collection は、 列だと明示したものだけを読む
            columns.AddRange(allProps
                .Where(p => IsMapped(p) && HasPublicSetter(p) && !constructorMembers.Contains(p.Name)
                    && (!IsCollection(p.Type) || TryGetExplicitColumnName(p) is not null))
                .Select(p => ToColumn(p, namingKind, constructorParameterName: null)));
            var mode = columns.Count == constructorColumns ? EntityConstructionMode.PositionalRecord : EntityConstructionMode.CtorAndProps;
            return new EntityShapeModel(typeFullName, mode, new EquatableArray<EntityColumnBinding>(columns.ToArray()), tableName);
        }

        var properties = InheritedProperties.Get(named).Where(IsMapped).ToList();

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
                // 計算で求める property のように、 値を設定できないものは列ではない
                if (!ctorParamNames.Contains(p.Name) && HasPublicSetter(p))
                {
                    ordered.Add(p);
                }
            }

            var columns = ordered
                .Select(p =>
                {
                    var explicitColumn = TryGetExplicitColumnName(p);
                    return new EntityColumnBinding(
                        ColumnName: explicitColumn ?? NamingConvention.Convert(namingKind, p.Name),
                        MemberName: p.Name,
                        MemberTypeFullName: FormatType(p.Type),
                        IsNullable: IsNullableMember(p.Type),
                        ExplicitColumnName: explicitColumn,
                        IsEnum: IsEnumType(p.Type),
                        EnumUnderlyingTypeFullName: GetEnumUnderlyingTypeName(p.Type),
                        ConstructorParameterName: ctor.Parameters.FirstOrDefault(x => string.Equals(x.Name, p.Name, System.StringComparison.OrdinalIgnoreCase))?.Name);
                })
                .ToArray();
            return new EntityShapeModel(typeFullName, EntityConstructionMode.CtorAndProps, new EquatableArray<EntityColumnBinding>(columns), tableName);
        }

        // 3) init/set properties: parameterless ctor (or implicit), all init/set
        {
            var columns = properties
                .Where(HasPublicSetter)
                .Select(p =>
                {
                    var explicitColumn = TryGetExplicitColumnName(p);
                    return new EntityColumnBinding(
                        ColumnName: explicitColumn ?? NamingConvention.Convert(namingKind, p.Name),
                        MemberName: p.Name,
                        MemberTypeFullName: FormatType(p.Type),
                        IsNullable: IsNullableMember(p.Type),
                        ExplicitColumnName: explicitColumn,
                        IsEnum: IsEnumType(p.Type),
                        EnumUnderlyingTypeFullName: GetEnumUnderlyingTypeName(p.Type));
                })
                .ToArray();
            return new EntityShapeModel(typeFullName, EntityConstructionMode.InitProperties, new EquatableArray<EntityColumnBinding>(columns), tableName);
        }
    }

    private static bool IsMapped(IPropertySymbol property)
        => !property.IsImplicitlyDeclared
            && property.DeclaredAccessibility == Accessibility.Public
            && (HasPublicSetter(property) || property.GetMethod is { DeclaredAccessibility: Accessibility.Public })
            && !property.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == NullcoTransientAttributeMetadataName);

    private static bool HasPublicSetter(IPropertySymbol property)
        => property.SetMethod is { DeclaredAccessibility: Accessibility.Public };

    private static bool IsCollection(ITypeSymbol type)
        => type.SpecialType != SpecialType.System_String
            && type is not IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }
            && (type.TypeKind == TypeKind.Array || type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                || type.AllInterfaces.Any(static i => i.SpecialType == SpecialType.System_Collections_IEnumerable));

    private static EntityColumnBinding ToColumn(IPropertySymbol property, NamingConventionKind namingKind, string? constructorParameterName)
    {
        var explicitColumn = TryGetExplicitColumnName(property);
        return new EntityColumnBinding(
            ColumnName: explicitColumn ?? NamingConvention.Convert(namingKind, property.Name),
            MemberName: property.Name,
            MemberTypeFullName: FormatType(property.Type),
            IsNullable: IsNullableMember(property.Type),
            ExplicitColumnName: explicitColumn,
            IsEnum: IsEnumType(property.Type),
            EnumUnderlyingTypeFullName: GetEnumUnderlyingTypeName(property.Type),
            ConstructorParameterName: constructorParameterName);
    }

    private static string? TryGetExplicitTableName(INamedTypeSymbol type)
    {
        foreach (var attr in type.GetAttributes())
        {
            var fullName = attr.AttributeClass?.ToDisplayString();
            if (fullName == NullcoTableAttributeMetadataName
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string name
                && !string.IsNullOrEmpty(name))
            {
                return name;
            }
        }
        return null;
    }

    private static string? TryGetExplicitColumnName(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            var fullName = attr.AttributeClass?.ToDisplayString();
            if (fullName == NullcoColumnAttributeMetadataName
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string name
                && !string.IsNullOrEmpty(name))
            {
                return name;
            }
        }
        return null;
    }

    private static bool TryGetPositionalRecord(INamedTypeSymbol type, out IMethodSymbol? primaryCtor)
    {
        primaryCtor = null;
        if (!type.IsRecord)
        {
            return false;
        }

        var properties = InheritedProperties.Get(type);
        // record の primary ctor は declaring syntax から判定するのが確実だが、 ここでは
        // 「ctor の各パラメータと同名の public property が自動生成されている」ことで判定
        foreach (var ctor in type.InstanceConstructors)
        {
            if (ctor.Parameters.Length == 0)
            {
                continue;
            }
            var allParamsHaveProperty = ctor.Parameters.All(p =>
                properties.Any(prop =>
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

    internal static bool IsEnumType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0].TypeKind == TypeKind.Enum;
        }
        return type.TypeKind == TypeKind.Enum;
    }

    /// <summary>
    /// v3.0 N-1: enum の underlying 型 ("byte"/"short"/"int"/"long" 等) を返す。 enum でなければ null。
    /// </summary>
    internal static string? GetEnumUnderlyingTypeName(ITypeSymbol type)
    {
        var effective = type;
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            effective = named.TypeArguments[0];
        }
        if (effective.TypeKind != TypeKind.Enum)
        {
            return null;
        }
        if (effective is INamedTypeSymbol enumNamed && enumNamed.EnumUnderlyingType is { } underlying)
        {
            return underlying.SpecialType switch
            {
                SpecialType.System_Byte => "byte",
                SpecialType.System_SByte => "sbyte",
                SpecialType.System_Int16 => "short",
                SpecialType.System_UInt16 => "ushort",
                SpecialType.System_Int32 => "int",
                SpecialType.System_UInt32 => "uint",
                SpecialType.System_Int64 => "long",
                SpecialType.System_UInt64 => "ulong",
                _ => "int",
            };
        }
        return "int";
    }

    private static bool IsNullableMember(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return true;
        }
        return type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType;
    }

    internal static string FormatType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
    }
}
