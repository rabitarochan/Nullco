using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Nullco.Aggregates;

/// <summary>集約 repository の判定と、 symbol 操作の共通 helper。</summary>
internal static class AggregateSymbols
{
    public const string AbstractionsNamespace = "Nullco.Abstractions";

    public static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>ICrudRepository / IAsyncCrudRepository の型引数。 実装していなければ <c>null</c>。</summary>
    public static (INamedTypeSymbol Aggregate, ITypeSymbol Id)? TryGetAggregate(INamedTypeSymbol repository)
    {
        foreach (var contract in repository.AllInterfaces)
        {
            if (IsNullcoContract(contract)
                && contract.Name is "ICrudRepository" or "IAsyncCrudRepository"
                && contract.TypeArguments.Length == 2
                && contract.TypeArguments[0] is INamedTypeSymbol aggregate)
            {
                return (aggregate, contract.TypeArguments[1]);
            }
        }
        return null;
    }

    public static bool IsNullcoContract(INamedTypeSymbol contract)
        => contract.ContainingNamespace?.ToDisplayString() == AbstractionsNamespace;

    public static string Display(ITypeSymbol type) => type.ToDisplayString(TypeFormat);

    public static string Identifier(string name)
        => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    public static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

    public static AttributeData? FindAttribute(IEnumerable<AttributeData> attributes, string shortName)
        => attributes.FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Nullco.Nullco" + shortName + "Attribute");

    public static string? NamedString(AttributeData? attribute, string name)
    {
        if (attribute is null)
        {
            return null;
        }
        foreach (var argument in attribute.NamedArguments)
        {
            if (argument.Key == name && argument.Value.Value is string { Length: > 0 } value)
            {
                return value;
            }
        }
        return null;
    }

    public static string? ConstructorString(AttributeData? attribute)
        => attribute is { ConstructorArguments.Length: > 0 } && attribute.ConstructorArguments[0].Value is string { Length: > 0 } value
            ? value
            : null;

    public static ITypeSymbol StripNullable(ITypeSymbol type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

    public static bool IsNullable(ITypeSymbol type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T }
            || (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated);

    public static bool IsAbstractionsType(ITypeSymbol type, string name)
        => type.Name == name && type.ContainingNamespace?.ToDisplayString() == AbstractionsNamespace;

    /// <summary>継承元を先頭に、 public / internal の instance property を宣言順で返す。</summary>
    public static List<IPropertySymbol> GetProperties(INamedTypeSymbol type)
    {
        var chain = new Stack<INamedTypeSymbol>();
        for (var current = type; current is { SpecialType: SpecialType.None }; current = current.BaseType)
        {
            chain.Push(current);
        }
        var result = new List<IPropertySymbol>();
        foreach (var declaring in chain)
        {
            foreach (var property in declaring.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic || property.IsIndexer || property.IsImplicitlyDeclared && property.Name == "EqualityContract")
                {
                    continue;
                }
                // override / new は派生側で置き換える
                var existing = result.FindIndex(p => p.Name == property.Name);
                if (existing >= 0)
                {
                    result[existing] = property;
                }
                else
                {
                    result.Add(property);
                }
            }
        }
        return result;
    }
}
