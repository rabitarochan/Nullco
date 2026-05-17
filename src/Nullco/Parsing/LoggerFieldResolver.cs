using Microsoft.CodeAnalysis;
using System.Linq;

namespace Nullco.Parsing;

/// <summary>
/// v3.3 PR#17 H-11: Repository クラス内で <c>[NullcoLogger]</c> が付いた field / property を 1 件検出する。
/// 対象型は <c>Microsoft.Extensions.Logging.ILogger</c> もしくは <c>ILogger&lt;T&gt;</c> 派生。
/// 該当が無ければ null を返し、 emit 段では logging 関連コードを一切 emit しない (opt-in、 誤検出防止)。
/// </summary>
internal static class LoggerFieldResolver
{
    internal const string NullcoLoggerAttributeMetadataName = "Nullco.NullcoLoggerAttribute";
    internal const string ILoggerMetadataName = "Microsoft.Extensions.Logging.ILogger";
    internal const string ILoggerGenericMetadataName = "Microsoft.Extensions.Logging.ILogger`1";

    public static string? Resolve(INamedTypeSymbol type, Compilation compilation)
    {
        var iLoggerSymbol = compilation.GetTypeByMetadataName(ILoggerMetadataName);
        var iLoggerGenericSymbol = compilation.GetTypeByMetadataName(ILoggerGenericMetadataName);
        if (iLoggerSymbol is null && iLoggerGenericSymbol is null)
        {
            // Microsoft.Extensions.Logging.Abstractions が参照されていない → そもそも logger 経路を作れない
            return null;
        }

        foreach (var member in type.GetMembers())
        {
            string memberName;
            ITypeSymbol memberType;
            switch (member)
            {
                case IFieldSymbol f when !f.IsImplicitlyDeclared:
                    memberName = f.Name;
                    memberType = f.Type;
                    break;
                case IPropertySymbol p when !p.IsImplicitlyDeclared:
                    memberName = p.Name;
                    memberType = p.Type;
                    break;
                default:
                    continue;
            }

            var hasAttribute = member.GetAttributes().Any(static a =>
                a.AttributeClass?.ToDisplayString() == NullcoLoggerAttributeMetadataName);
            if (!hasAttribute) continue;

            // 型チェック: ILogger / ILogger<T> いずれかにアサイン可能か
            if (IsLoggerType(memberType, iLoggerSymbol, iLoggerGenericSymbol))
            {
                return memberName;
            }
        }
        return null;
    }

    private static bool IsLoggerType(ITypeSymbol type, INamedTypeSymbol? iLogger, INamedTypeSymbol? iLoggerGeneric)
    {
        // 自身もしくは祖先が ILogger / ILogger<T> なら true
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current is INamedTypeSymbol named)
            {
                if (iLogger is not null && SymbolEqualityComparer.Default.Equals(named, iLogger)) return true;
                if (iLoggerGeneric is not null && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, iLoggerGeneric)) return true;
            }
            // interface 実装も拾う
            foreach (var i in current.AllInterfaces)
            {
                if (iLogger is not null && SymbolEqualityComparer.Default.Equals(i, iLogger)) return true;
                if (iLoggerGeneric is not null && SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, iLoggerGeneric)) return true;
            }
        }
        return false;
    }
}
