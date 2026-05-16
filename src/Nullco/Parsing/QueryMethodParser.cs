using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nullco.Parsing;

internal static class QueryMethodParser
{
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

        var bind = ParameterBinder.Bind(method, sql, compilation, cancellationToken);

        EntityShapeModel? entity = null;
        if (returnShape.Kind == ReturnShapeKind.SingleEntity
            || returnShape.Kind == ReturnShapeKind.Collection
            || returnShape.Kind == ReturnShapeKind.AsyncEnumerable)
        {
            var entityType = UnwrapEntityType(method.ReturnType, returnShape, compilation);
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
            Parameters: bind.Parameters,
            SignatureParameters: bind.SignatureParameters,
            CancellationTokenParamName: bind.CancellationTokenParamName,
            TransactionParamName: bind.TransactionParamName,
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
            Method: queryMethod,
            BindDiagnostics: bind.Diagnostics);
    }

    private static ITypeSymbol? UnwrapEntityType(ITypeSymbol returnType, ReturnShape shape, Compilation compilation)
    {
        // shape.ElementType (fully-qualified, no global::) を信用してシンボルを再解決
        if (!string.IsNullOrEmpty(shape.ElementType))
        {
            var fromShape = compilation.GetTypeByMetadataName(shape.ElementType);
            if (fromShape is not null)
            {
                return fromShape;
            }
        }

        var taskT = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
        var valueTaskT = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");

        if (returnType is INamedTypeSymbol named && named.IsGenericType)
        {
            var def = named.OriginalDefinition;
            if ((taskT is not null && SymbolEqualityComparer.Default.Equals(def, taskT))
                || (valueTaskT is not null && SymbolEqualityComparer.Default.Equals(def, valueTaskT)))
            {
                return UnwrapElement(named.TypeArguments[0]);
            }
        }
        return UnwrapElement(returnType);
    }

    private static ITypeSymbol UnwrapElement(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return named.TypeArguments[0];
            }
            // 単一型引数のコレクション系
            if (named.IsGenericType && named.TypeArguments.Length == 1)
            {
                var defName = named.OriginalDefinition.ToDisplayString();
                if (defName is "System.Collections.Generic.List<T>"
                    or "System.Collections.Generic.IList<T>"
                    or "System.Collections.Generic.IEnumerable<T>"
                    or "System.Collections.Generic.IReadOnlyList<T>"
                    or "System.Collections.Generic.IReadOnlyCollection<T>"
                    or "System.Collections.Generic.ICollection<T>"
                    or "System.Collections.Generic.IAsyncEnumerable<T>")
                {
                    return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                }
            }
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }
}
