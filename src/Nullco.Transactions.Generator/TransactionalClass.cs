using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Nullco.Transactions.Generator;

/// <summary>generator と analyzer で共有する、 属性と interface の決まり。</summary>
internal static class TransactionalClass
{
    public const string AttributeName = "Nullco.Transactions.NullcoTransactionalAttribute";
    public const string ManagerName = "Nullco.Transactions.DbTransactionManager";
    public const string InjectionNamespace = "Microsoft.Extensions.DependencyInjection";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static AttributeData? FindAttribute(IMethodSymbol method)
        => method.GetAttributes().FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == AttributeName);

    /// <summary>プロパティの accessor などは含まない。 属性を付けても生成できず、 NLT002 になる。</summary>
    public static IEnumerable<IMethodSymbol> TransactionalMethods(INamedTypeSymbol type)
        => type.GetMembers().OfType<IMethodSymbol>().Where(static m => IsMethod(m) && FindAttribute(m) is not null);

    public static bool IsMethod(IMethodSymbol method) => method.MethodKind is MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation;

    /// <summary>
    /// 包む interface。 IDisposable や IEquatable のような System の interface は、 他の interface が継承していなければ包まない。
    /// class を破棄するのは DI container で、 包んだ側ではない。
    /// </summary>
    public static ImmutableArray<INamedTypeSymbol> Interfaces(INamedTypeSymbol type)
    {
        var own = type.AllInterfaces.Where(static i => i.ContainingNamespace.ToDisplayString() != "System").ToList();
        return type.AllInterfaces.Where(i => own.Contains(i, SymbolEqualityComparer.Default) || own.Any(o => Inherits(o, i))).ToImmutableArray();
    }

    /// <summary>他の interface から継承しただけのものを除く。</summary>
    public static ImmutableArray<INamedTypeSymbol> DirectInterfaces(ImmutableArray<INamedTypeSymbol> interfaces)
        => interfaces.Where(i => !interfaces.Any(o => Inherits(o, i))).ToImmutableArray();

    /// <summary>生成する class と、 DI に登録するメソッドの名前に使う。</summary>
    public static string Name(INamedTypeSymbol type)
        => type.ContainingType is { } outer ? Name(outer) + "_" + type.Name : type.Name;

    public static string RegistrationName(INamedTypeSymbol type) => "AddTransactional" + Name(type);

    public static string Display(ITypeSymbol type) => type.ToDisplayString(TypeFormat);

    public static string Identifier(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static bool Inherits(INamedTypeSymbol derived, INamedTypeSymbol @base) => derived.AllInterfaces.Contains(@base, SymbolEqualityComparer.Default);
}
