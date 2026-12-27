using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Nullco.Models;
using Nullco.Parsing;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Aggregates;

/// <summary>集約ルートの型から、 埋め込みと関連を辿って <see cref="EntityModel"/> を組み立てる。</summary>
internal sealed class EntityModelBuilder(Compilation compilation, INamedTypeSymbol repository, ISet<string> handledTypes)
{
    private readonly Stack<INamedTypeSymbol> _path = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    /// <summary>mapping できない理由。 1 件でもあれば生成しない。</summary>
    public List<(string Message, Location? Location)> Errors { get; } = new();

    public List<DiagnosticInfo> Warnings { get; } = new();

    /// <summary>ルートの列。 key は <c>Address.City</c> 形式の path。 メソッド名クエリと projection の解決に使う。</summary>
    public List<(string Path, ITypeSymbol Type)> RootColumns { get; } = new();

    /// <summary>ルートの埋め込み。 projection が入れ子の型で読むときの解決に使う。</summary>
    public List<(string Path, bool IsNullable)> RootEmbeddeds { get; } = new();

    /// <summary>ルートの ID プロパティの型。</summary>
    public ITypeSymbol? RootIdType { get; private set; }

    public EntityModel? BuildRoot(INamedTypeSymbol root) => Build(root, isEmbedded: false, columnPath: string.Empty, idRole: false);

    private EntityModel? Build(INamedTypeSymbol type, bool isEmbedded, string? columnPath, bool idRole)
    {
        if (_path.Contains(type, SymbolEqualityComparer.Default))
        {
            Error($"'{type.Name}' contains itself, and an aggregate must be a tree. Use AggregateReference<T, TId> to point to another aggregate", type);
            return null;
        }
        _path.Push(type);
        try
        {
            var isRoot = _path.Count == 1;
            var properties = AggregateSymbols.GetProperties(type);
            var constructor = SelectConstructor(type, properties);
            if (constructor is null && !type.IsValueType)
            {
                Error($"'{type.Name}' has no accessible constructor that is parameterless or whose parameters all match property names", type);
                return null;
            }
            var parameters = constructor?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty;
            var hasExplicitId = properties.Any(p => Has(Attributes(p, parameters), "Id"));

            var models = new List<PropertyModel>();
            var parameterIndex = new int[parameters.Length];
            for (var i = 0; i < parameterIndex.Length; i++) parameterIndex[i] = -1;

            foreach (var property in properties)
            {
                var parameter = parameters.FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));
                var attributes = Attributes(property, parameters);
                if (Has(attributes, "Transient") || ImplementsMarkerContract(type, property))
                {
                    if (parameter is not null)
                    {
                        Error($"'{type.Name}.{property.Name}' is not persisted but the constructor used for loading requires it", property);
                    }
                    continue;
                }
                var role = GetRole(attributes);
                if (!isEmbedded && !hasExplicitId && property.Name == "Id")
                {
                    role |= ColumnRole.Id;
                }
                var model = BuildProperty(type, property, parameter, attributes, role, isEmbedded, isRoot, columnPath, idRole);
                if (model is null)
                {
                    continue;
                }
                if (parameter is not null)
                {
                    parameterIndex[parameter.Ordinal] = models.Count;
                }
                models.Add(model);
            }

            for (var i = 0; i < parameterIndex.Length; i++)
            {
                if (parameterIndex[i] < 0)
                {
                    // 原因は BuildProperty か Transient の検査で報告済み
                    return null;
                }
            }
            Validate(type, models, isEmbedded, isRoot);

            var table = AggregateSymbols.FindAttribute(type.GetAttributes(), "Table");
            return new EntityModel(
                AggregateSymbols.Display(type),
                type.Name,
                AggregateSymbols.NamedString(table, "Schema"),
                AggregateSymbols.ConstructorString(table),
                new EquatableArray<int>(parameterIndex),
                new EquatableArray<string>(parameters.Select(static p => p.Name).ToArray()),
                new EquatableArray<PropertyModel>(models.ToArray()));
        }
        finally
        {
            _path.Pop();
        }
    }

    private PropertyModel? BuildProperty(
        INamedTypeSymbol owner,
        IPropertySymbol property,
        IParameterSymbol? parameter,
        List<AttributeData> attributes,
        ColumnRole role,
        bool isEmbedded,
        bool isRoot,
        string? columnPath,
        bool idRole)
    {
        if (property.GetMethod is not { } getter || !IsAccessible(getter))
        {
            if (parameter is not null || property.DeclaredAccessibility == Accessibility.Public)
            {
                WarnNotMapped(owner, property);
            }
            if (parameter is not null)
            {
                Error($"'{owner.Name}.{property.Name}' has no accessible getter", property);
            }
            return null;
        }

        var setter = property.SetMethod is { } s && IsAccessible(s) ? s : null;
        var assign = setter switch
        {
            { IsInitOnly: false } => AssignMode.Set,
            { IsInitOnly: true } when owner.IsRecord || owner.IsValueType => AssignMode.With,
            _ => AssignMode.None,
        };
        var inInitializer = parameter is null && setter is not null;
        var typeName = AggregateSymbols.Display(property.Type);
        var isNullable = AggregateSymbols.IsNullable(property.Type);
        var memberPath = columnPath is null ? null : columnPath.Length == 0 ? property.Name : columnPath + "." + property.Name;

        var isEmbeddedProperty = Has(attributes, "Embedded");
        var hasHandler = handledTypes.Contains(EntityShapeAnalyzer.FormatType(property.Type));
        var child = isEmbeddedProperty || hasHandler ? null : ClassifyChild(property.Type);
        if (child is { } relation)
        {
            if (assign == AssignMode.None && CanRefill(property, relation.Kind, parameter, setter))
            {
                assign = AssignMode.Refill;
            }
            if (assign == AssignMode.None)
            {
                if (parameter is null && setter is null && !IsAutoProperty(property))
                {
                    // 計算プロパティ
                    return null;
                }
                Error($"'{owner.Name}.{property.Name}' is a relation, so it needs a setter or a mutable collection", property);
                return null;
            }
            if (isEmbedded)
            {
                Error($"'{owner.Name}.{property.Name}' is a relation inside an embedded object, which is not supported", property);
                return null;
            }
            if ((role & ~ColumnRole.ReadOnly) != 0)
            {
                Error($"'{owner.Name}.{property.Name}' is a relation and accepts only [NullcoReadOnly] and [NullcoMappedCollection]", property);
                return null;
            }
            var mapped = AggregateSymbols.FindAttribute(attributes, "MappedCollection");
            var nested = Build(relation.Element, isEmbedded: false, columnPath: null, idRole: false);
            if (nested is null)
            {
                return null;
            }
            return new PropertyModel(
                property.Name, typeName, PropertyKind.Child, isNullable, inInitializer, assign,
                Role: role,
                Nested: nested,
                ChildKind: relation.Kind,
                Key: relation.Key is null ? null : ToValue(relation.Key),
                IdColumn: AggregateSymbols.NamedString(mapped, "IdColumn"),
                KeyColumn: AggregateSymbols.NamedString(mapped, "KeyColumn"));
        }

        if (parameter is null && setter is null)
        {
            if (IsAutoProperty(property) || attributes.Any(a => a.AttributeClass?.ToDisplayString().StartsWith("Nullco.Nullco", StringComparison.Ordinal) == true))
            {
                WarnNotMapped(owner, property);
            }
            return null;
        }

        if (isEmbeddedProperty)
        {
            if (AggregateSymbols.StripNullable(property.Type) is not INamedTypeSymbol embeddedType
                || embeddedType.TypeKind is not (TypeKind.Class or TypeKind.Struct))
            {
                Error($"'{owner.Name}.{property.Name}' is marked [NullcoEmbedded] but its type is not a class or struct", property);
                return null;
            }
            var isId = (role & ColumnRole.Id) != 0;
            if (isId && isRoot)
            {
                RootIdType = AggregateSymbols.StripNullable(property.Type);
            }
            if (memberPath is not null)
            {
                RootEmbeddeds.Add((memberPath, isNullable));
            }
            var nested = Build(embeddedType, isEmbedded: true, memberPath, idRole || isId);
            if (nested is null)
            {
                return null;
            }
            return new PropertyModel(
                property.Name, typeName, PropertyKind.Embedded, isNullable, inInitializer, assign,
                Role: role,
                Nested: nested,
                Prefix: AggregateSymbols.NamedString(AggregateSymbols.FindAttribute(attributes, "Embedded"), "Prefix") ?? string.Empty,
                IsValueType: embeddedType.IsValueType);
        }

        if (!hasHandler && !IsColumnType(property.Type))
        {
            Error($"'{owner.Name}.{property.Name}' has the unsupported type '{property.Type.ToDisplayString()}'. Mark it [NullcoTransient], [NullcoEmbedded], or register an INullcoTypeHandler", property);
            return null;
        }
        if (idRole)
        {
            role |= ColumnRole.Id;
        }
        if (isEmbedded && !idRole && role != ColumnRole.None)
        {
            Error($"'{owner.Name}.{property.Name}' is inside an embedded object, where only [NullcoColumn] and nested [NullcoEmbedded] are supported", property);
            return null;
        }
        if (isRoot && (role & ColumnRole.Id) != 0)
        {
            RootIdType = AggregateSymbols.StripNullable(property.Type);
        }
        if (memberPath is not null)
        {
            RootColumns.Add((memberPath, property.Type));
        }
        return new PropertyModel(
            property.Name, typeName, PropertyKind.Column, isNullable, inInitializer, assign,
            Value: ToValue(property.Type),
            ExplicitColumnName: AggregateSymbols.ConstructorString(AggregateSymbols.FindAttribute(attributes, "Column")),
            Role: role,
            Sequence: AggregateSymbols.ConstructorString(AggregateSymbols.FindAttribute(attributes, "Sequence")));
    }

    private void Validate(INamedTypeSymbol type, List<PropertyModel> models, bool isEmbedded, bool isRoot)
    {
        if (isEmbedded)
        {
            return;
        }
        var ids = models.Count(m => (m.Role & ColumnRole.Id) != 0);
        if (ids > 1)
        {
            Error($"'{type.Name}' has more than one [NullcoId]. Put a composite key in one [NullcoId, NullcoEmbedded] property", type);
        }
        if (isRoot && ids == 0)
        {
            Error($"'{type.Name}' has no ID. Mark a property [NullcoId] or name it 'Id'", type);
        }
        if (models.Count(m => (m.Role & ColumnRole.Version) != 0) > 1)
        {
            Error($"'{type.Name}' has more than one [NullcoVersion]", type);
        }
        foreach (var model in models)
        {
            if (model.Kind != PropertyKind.Column)
            {
                continue;
            }
            const ColumnRole assigned = ColumnRole.Version | ColumnRole.CreatedDate | ColumnRole.LastModifiedDate | ColumnRole.CreatedBy | ColumnRole.LastModifiedBy;
            if ((model.Role & assigned) != 0 && model.Assign == AssignMode.None)
            {
                Error($"'{type.Name}.{model.Name}' is assigned by Nullco, so it needs a setter (or an init accessor on a record)", type);
            }
            if ((model.Role & ColumnRole.Version) != 0 && model.Value!.TypeFullName is not ("int" or "long" or "short"))
            {
                Error($"'{type.Name}.{model.Name}' is marked [NullcoVersion] but is not an int, long or short", type);
            }
            if ((model.Role & (ColumnRole.CreatedDate | ColumnRole.LastModifiedDate)) != 0
                && model.Value!.TypeFullName is not ("System.DateTimeOffset" or "System.DateTime"))
            {
                Error($"'{type.Name}.{model.Name}' is an audit date but is not a DateTimeOffset or DateTime", type);
            }
            if (model.Sequence is not null && (model.Role & ColumnRole.Id) == 0)
            {
                Error($"'{type.Name}.{model.Name}' is marked [NullcoSequence], which is supported only on the ID", type);
            }
        }
        // 同じテーブルの同じ参照列を使う関連が 2 つあると、 読み込み時に互いの行が混ざる
        foreach (var group in models.Where(static m => m.Kind == PropertyKind.Child)
            .GroupBy(static m => (m.Nested!.Schema, m.Nested.ExplicitTableName ?? m.Nested.ClassName, m.IdColumn))
            .Where(static g => g.Count() > 1))
        {
            Error($"'{type.Name}' has relations {string.Join(" and ", group.Select(static m => "'" + m.Name + "'"))} that share the same table and parent column. Give each its own [NullcoMappedCollection(IdColumn = ...)]", type);
        }
        foreach (var model in models)
        {
            // 自前の ID も key も無い行は孫から参照できない
            if (model is { Kind: PropertyKind.Child, ChildKind: ChildKind.Set or ChildKind.Bag, Nested: { } nested }
                && nested.Properties.Any(static p => p.Kind == PropertyKind.Child)
                && !nested.Properties.Any(static p => (p.Role & ColumnRole.Id) != 0))
            {
                Error($"'{nested.ClassName}' has relations of its own, so it needs an ID, or '{type.Name}.{model.Name}' must be a list or dictionary", type);
            }
        }
    }

    // ---------- 型の分類 ----------

    private readonly record struct Relation(ChildKind Kind, INamedTypeSymbol Element, ITypeSymbol? Key);

    private static Relation? ClassifyChild(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return IsEntityType(array.ElementType) ? new Relation(ChildKind.Array, (INamedTypeSymbol)Strip(array.ElementType), null) : null;
        }
        if (type is not INamedTypeSymbol named)
        {
            return null;
        }
        if (named.IsGenericType && named.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic")
        {
            var element = named.TypeArguments[named.TypeArguments.Length - 1];
            if (!IsEntityType(element))
            {
                return null;
            }
            ChildKind? kind = named.Name switch
            {
                "List" or "IList" or "IReadOnlyList" or "IEnumerable" => ChildKind.List,
                "HashSet" or "ISet" or "IReadOnlySet" => ChildKind.Set,
                "ICollection" or "IReadOnlyCollection" => ChildKind.Bag,
                "Dictionary" or "IDictionary" or "IReadOnlyDictionary" => ChildKind.Map,
                _ => null,
            };
            return kind is { } k
                ? new Relation(k, (INamedTypeSymbol)Strip(element), k == ChildKind.Map ? named.TypeArguments[0] : null)
                : null;
        }
        return IsEntityType(named) ? new Relation(ChildKind.Single, (INamedTypeSymbol)Strip(named), null) : null;
    }

    private static ITypeSymbol Strip(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

    private static bool IsEntityType(ITypeSymbol type)
        => type is INamedTypeSymbol { TypeKind: TypeKind.Class, SpecialType: SpecialType.None, IsGenericType: false }
            && !IsSystemType(type);

    private static bool IsSystemType(ITypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal);
    }

    /// <summary>driver に渡せる見込みのある型。 struct と System の型は GetFieldValue に任せる。</summary>
    private static bool IsColumnType(ITypeSymbol type)
    {
        var stripped = AggregateSymbols.StripNullable(type);
        return stripped switch
        {
            IArrayTypeSymbol array => IsColumnType(array.ElementType),
            { SpecialType: SpecialType.System_Object } => false,
            { TypeKind: TypeKind.Enum or TypeKind.Struct } => true,
            INamedTypeSymbol { IsGenericType: true, Name: "List" } list => IsColumnType(list.TypeArguments[0]),
            INamedTypeSymbol { TypeKind: TypeKind.Class, IsGenericType: false } => IsSystemType(stripped),
            _ => false,
        };
    }

    internal static ValueTypeModel ToValue(ITypeSymbol type)
    {
        var isNullable = AggregateSymbols.IsNullable(type);
        var stripped = AggregateSymbols.StripNullable(type);
        if (stripped is INamedTypeSymbol { TypeArguments.Length: 2 } reference && AggregateSymbols.IsAbstractionsType(reference, "AggregateReference"))
        {
            var id = ToValue(reference.TypeArguments[1]);
            return id with { IsNullable = isNullable, ReferenceTypeName = AggregateSymbols.Display(reference) };
        }
        return new ValueTypeModel(
            EntityShapeAnalyzer.FormatType(stripped),
            isNullable,
            EntityShapeAnalyzer.IsEnumType(stripped),
            EntityShapeAnalyzer.GetEnumUnderlyingTypeName(stripped));
    }

    // ---------- constructor と attribute ----------

    /// <summary>明示指定、 引数なし、 全引数がプロパティ名と一致する最大の constructor の順に選ぶ。</summary>
    private IMethodSymbol? SelectConstructor(INamedTypeSymbol type, List<IPropertySymbol> properties)
    {
        if (type.IsAbstract)
        {
            return null;
        }
        var accessible = type.InstanceConstructors.Where(IsAccessible).ToList();
        var marked = accessible.FirstOrDefault(c => AggregateSymbols.FindAttribute(c.GetAttributes(), "PersistenceConstructor") is not null);
        if (marked is not null)
        {
            return MatchesProperties(marked, properties) ? marked : null;
        }
        var candidates = accessible
            .Where(c => MatchesProperties(c, properties) && !IsCopyConstructor(c, type))
            .OrderBy(c => c.Parameters.Length)
            .ToList();
        // struct には常に暗黙の引数なし constructor があるため、 値を受け取る方を優先する
        return !type.IsValueType && candidates.Count > 0 && candidates[0].Parameters.Length == 0
            ? candidates[0]
            : candidates.LastOrDefault();
    }

    private static bool MatchesProperties(IMethodSymbol constructor, List<IPropertySymbol> properties)
        => constructor.Parameters.All(p => properties.Any(x =>
            string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase)
            && SymbolEqualityComparer.Default.Equals(x.Type, p.Type)));

    private static bool IsCopyConstructor(IMethodSymbol constructor, INamedTypeSymbol type)
        => constructor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type);

    private static List<AttributeData> Attributes(IPropertySymbol property, ImmutableArray<IParameterSymbol> parameters)
    {
        var list = property.GetAttributes().ToList();
        foreach (var parameter in parameters)
        {
            if (string.Equals(parameter.Name, property.Name, StringComparison.OrdinalIgnoreCase))
            {
                list.AddRange(parameter.GetAttributes());
            }
        }
        return list;
    }

    private static bool Has(List<AttributeData> attributes, string shortName)
        => AggregateSymbols.FindAttribute(attributes, shortName) is not null;

    private static ColumnRole GetRole(List<AttributeData> attributes)
    {
        var role = ColumnRole.None;
        foreach (ColumnRole candidate in Enum.GetValues(typeof(ColumnRole)))
        {
            if (candidate != ColumnRole.None && Has(attributes, candidate.ToString()))
            {
                role |= candidate;
            }
        }
        return role;
    }

    private bool IsAccessible(ISymbol symbol) => compilation.IsSymbolAccessibleWithin(symbol, repository);

    /// <summary>IPersistable.IsNew などの、 Nullco が読むだけで保存しないメンバー。</summary>
    private static bool ImplementsMarkerContract(INamedTypeSymbol type, IPropertySymbol property)
        => type.AllInterfaces.Any(i => AggregateSymbols.IsNullcoContract(i)
            && i.GetMembers().OfType<IPropertySymbol>().Any(m => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(m), property)));

    private static bool IsAutoProperty(IPropertySymbol property)
        => property.ContainingType.GetMembers().OfType<IFieldSymbol>()
            .Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property));

    /// <summary>読み込み時に Nullco が作った、 または entity が初期化したコレクションへ後から詰められるか。</summary>
    private static bool CanRefill(IPropertySymbol property, ChildKind kind, IParameterSymbol? parameter, IMethodSymbol? setter)
    {
        if (kind is ChildKind.Single or ChildKind.Array)
        {
            return false;
        }
        if (parameter is not null || setter is not null)
        {
            return true;
        }
        return IsAutoProperty(property)
            && property.Type.Name is "List" or "IList" or "ICollection" or "HashSet" or "ISet" or "Dictionary" or "IDictionary";
    }

    // ---------- 診断 ----------

    private void Error(string message, ISymbol symbol) => Errors.Add((message, symbol.Locations.FirstOrDefault()));

    private void WarnNotMapped(INamedTypeSymbol owner, IPropertySymbol property)
    {
        var name = owner.Name + "." + property.Name;
        if (!_warned.Add(name))
        {
            return;
        }
        var location = property.Locations.FirstOrDefault();
        Warnings.Add(new DiagnosticInfo(
            NullcoDiagnostics.Nlc020PropertyNotMapped,
            location is null ? null : LocationInfo.CreateFrom(location),
            new EquatableArray<string>(new[] { name })));
    }
}
