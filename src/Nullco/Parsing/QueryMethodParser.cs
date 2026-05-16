using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Models;
using System.Linq;
using System.Threading;

namespace Nullco.Parsing;

internal static class QueryMethodParser
{
    public static QueryMethodModel? Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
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

        var sql = attributeData.ConstructorArguments.Length > 0
                  && attributeData.ConstructorArguments[0].Value is string s
            ? s
            : string.Empty;

        var location = LocationInfo.CreateFrom(methodNode) ?? default;

        return new QueryMethodModel(
            MethodName: method.Name,
            Sql: sql,
            ReturnShape: default,
            Entity: null,
            Parameters: EquatableArray<ParameterModel>.Empty,
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: location);
    }
}
