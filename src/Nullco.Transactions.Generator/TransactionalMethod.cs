using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Nullco.Transactions.Generator;

/// <summary>generator、 analyzer、 code fix で共有する、 宣言と本体の対応の決まり。</summary>
internal static class TransactionalMethod
{
    public const string AttributeName = "Nullco.Transactions.NullcoTransactionalAttribute";
    public const string ManagerName = "Nullco.Transactions.DbTransactionManager";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>PlaceAsync は PlaceCoreAsync、 Place は PlaceCore。</summary>
    public static string BodyName(string name)
        => name.Length > "Async".Length && name.EndsWith("Async", StringComparison.Ordinal)
            ? name.Substring(0, name.Length - "Async".Length) + "CoreAsync"
            : name + "Core";

    public static AttributeData? FindAttribute(IMethodSymbol method)
        => method.GetAttributes().FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == AttributeName);

    public static IMethodSymbol? FindBody(IMethodSymbol method)
        => method.ContainingType.GetMembers(BodyName(method.Name)).OfType<IMethodSymbol>().FirstOrDefault(m => IsBodyOf(m, method));

    public static bool IsBodyOf(IMethodSymbol body, IMethodSymbol method)
        => body.Name == BodyName(method.Name)
            && body.Arity == method.Arity
            && (body.IsStatic || !method.IsStatic)
            && body.Parameters.Length == method.Parameters.Length
            && IsSameType(body.ReturnType, method.ReturnType)
            && body.RefKind == method.RefKind
            && body.Parameters.Zip(method.Parameters, static (a, b) => a.RefKind == b.RefKind && IsSameType(a.Type, b.Type)).All(static same => same);

    public static string Display(ITypeSymbol type) => type.ToDisplayString(TypeFormat);

    public static string Identifier(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    public static string TypeParameters(ImmutableArray<ITypeParameterSymbol> parameters)
        => parameters.IsEmpty ? string.Empty : "<" + string.Join(", ", parameters.Select(static p => Identifier(p.Name))) + ">";

    public static string Modifier(IParameterSymbol parameter) => parameter.RefKind switch
    {
        RefKind.None => parameter.IsParams ? "params " : string.Empty,
        RefKind.In => "in ",
        RefKind.Ref => "ref ",
        RefKind.Out => "out ",
        _ => "ref readonly ",
    };

    // 型引数はメソッドごとに別の symbol になるため、 名前ではなく位置で比べる
    private static bool IsSameType(ITypeSymbol left, ITypeSymbol right) => (left, right) switch
    {
        (ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } a, ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } b) => a.Ordinal == b.Ordinal,
        (IArrayTypeSymbol a, IArrayTypeSymbol b) => a.Rank == b.Rank && IsSameType(a.ElementType, b.ElementType),
        (INamedTypeSymbol { IsGenericType: true } a, INamedTypeSymbol { IsGenericType: true } b) =>
            SymbolEqualityComparer.Default.Equals(a.OriginalDefinition, b.OriginalDefinition)
            && SymbolEqualityComparer.Default.Equals(a.ContainingType, b.ContainingType)
            && a.TypeArguments.Zip(b.TypeArguments, IsSameType).All(static same => same),
        _ => SymbolEqualityComparer.Default.Equals(left, right),
    };
}
