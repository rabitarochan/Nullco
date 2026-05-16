using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Models;
using System.Linq;
using System.Threading;

namespace Nullco.Parsing;

internal static class QueryMethodParser
{
    internal const string CancellationTokenMetadataName = "System.Threading.CancellationToken";
    internal const string DbTransactionMetadataName = "System.Data.Common.DbTransaction";

    private static readonly SymbolDisplayFormat FullyQualifiedNoGlobal = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    public static RawQueryMethod? Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (context.TargetSymbol is not IMethodSymbol method)
        {
            return null;
        }
        if (context.TargetNode is not MethodDeclarationSyntax methodNode)
        {
            return null;
        }
        if (!methodNode.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword)))
        {
            return null;
        }

        var attributeData = context.Attributes.FirstOrDefault();
        if (attributeData is null)
        {
            return null;
        }

        if (method.ContainingType is not INamedTypeSymbol containingType)
        {
            return null;
        }

        var sql = attributeData.ConstructorArguments.Length > 0
                  && attributeData.ConstructorArguments[0].Value is string s
            ? s
            : string.Empty;

        var location = LocationInfo.CreateFrom(methodNode) ?? default;

        var compilation = context.SemanticModel.Compilation;
        var returnShape = ReturnShapeAnalyzer.Analyze(method.ReturnType, compilation);
        var connection = ConnectionResolver.Resolve(containingType, compilation);

        var ctSymbol = compilation.GetTypeByMetadataName(CancellationTokenMetadataName);
        var txSymbol = compilation.GetTypeByMetadataName(DbTransactionMetadataName);

        string? cancellationTokenParamName = null;
        string? transactionParamName = null;
        var parameters = new ParameterModel[method.Parameters.Length];
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var p = method.Parameters[i];
            var kind = ClassifyParameter(p.Type, ctSymbol, txSymbol);
            var isNullable = IsNullableParameter(p.Type);
            parameters[i] = new ParameterModel(
                Name: p.Name,
                TypeFullName: FormatType(p.Type),
                Kind: kind,
                IsNullable: isNullable);
            if (kind == ParameterKind.CancellationToken && cancellationTokenParamName is null)
            {
                cancellationTokenParamName = p.Name;
            }
            else if (kind == ParameterKind.Transaction && transactionParamName is null)
            {
                transactionParamName = p.Name;
            }
        }

        EntityShapeModel? entity = null;
        if (returnShape.Kind == ReturnShapeKind.SingleEntity)
        {
            var entityType = UnwrapEntityType(method.ReturnType, compilation);
            if (entityType is not null)
            {
                entity = EntityShapeAnalyzer.Analyze(entityType, compilation);
            }
        }

        var queryMethod = new QueryMethodModel(
            MethodName: method.Name,
            Sql: sql,
            ReturnShape: returnShape,
            Entity: entity,
            Parameters: new EquatableArray<ParameterModel>(parameters),
            CancellationTokenParamName: cancellationTokenParamName,
            TransactionParamName: transactionParamName,
            DialectTypeName: null,
            Location: location);

        var ns = containingType.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : string.Empty;

        return new RawQueryMethod(
            ContainingNamespace: ns,
            ContainingClassName: containingType.Name,
            ContainingAccessibility: containingType.DeclaredAccessibility.ToString().ToLowerInvariant(),
            ContainingArity: containingType.Arity,
            Connection: connection,
            Method: queryMethod);
    }

    private static ParameterKind ClassifyParameter(ITypeSymbol type, INamedTypeSymbol? ctSymbol, INamedTypeSymbol? txSymbol)
    {
        if (ctSymbol is not null && SymbolEqualityComparer.Default.Equals(type, ctSymbol))
        {
            return ParameterKind.CancellationToken;
        }
        if (txSymbol is not null && InheritsFromOrEquals(type, txSymbol))
        {
            return ParameterKind.Transaction;
        }
        // v1: スカラー扱い。POCO / IN 句は E-7/E-8。
        return ParameterKind.Scalar;
    }

    private static bool InheritsFromOrEquals(ITypeSymbol type, INamedTypeSymbol target)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, target))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsNullableParameter(ITypeSymbol type)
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

        // primitive keyword 表記 (int, string, ...) は SpecialType から復元
        var keyword = type.SpecialType switch
        {
            SpecialType.System_Boolean => "bool",
            SpecialType.System_Byte => "byte",
            SpecialType.System_SByte => "sbyte",
            SpecialType.System_Char => "char",
            SpecialType.System_Int16 => "short",
            SpecialType.System_UInt16 => "ushort",
            SpecialType.System_Int32 => "int",
            SpecialType.System_UInt32 => "uint",
            SpecialType.System_Int64 => "long",
            SpecialType.System_UInt64 => "ulong",
            SpecialType.System_Single => "float",
            SpecialType.System_Double => "double",
            SpecialType.System_Decimal => "decimal",
            SpecialType.System_String => "string",
            SpecialType.System_Object => "object",
            _ => null,
        };
        if (keyword is not null)
        {
            return keyword;
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
    }

    private static ITypeSymbol? UnwrapEntityType(ITypeSymbol returnType, Compilation compilation)
    {
        var taskT = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
        var valueTaskT = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");

        if (returnType is INamedTypeSymbol named && named.IsGenericType)
        {
            var def = named.OriginalDefinition;
            if ((taskT is not null && SymbolEqualityComparer.Default.Equals(def, taskT))
                || (valueTaskT is not null && SymbolEqualityComparer.Default.Equals(def, valueTaskT)))
            {
                return UnwrapNullable(named.TypeArguments[0]);
            }
        }
        return UnwrapNullable(returnType);
    }

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0];
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }
}
