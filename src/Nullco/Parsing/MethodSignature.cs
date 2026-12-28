using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Aggregates;
using Nullco.Models;

namespace Nullco.Parsing;

/// <summary>partial method の実装側の宣言。 修飾子、 戻り値、 引数が宣言側と同じでないと、 compiler が受け付けない。</summary>
internal static class MethodSignature
{
    public static string Build(IMethodSymbol method, MethodDeclarationSyntax declaration, ReturnShape shape)
    {
        var text = new StringBuilder();
        foreach (var modifier in declaration.Modifiers)
        {
            if (!modifier.IsKind(SyntaxKind.PartialKeyword) && !modifier.IsKind(SyntaxKind.AsyncKeyword))
            {
                text.Append(modifier.Text).Append(' ');
            }
        }
        if (shape.IsAsync)
        {
            text.Append("async ");
        }
        text.Append("partial ").Append(AggregateSymbols.Display(method.ReturnType)).Append(' ').Append(AggregateSymbols.Identifier(method.Name)).Append('(');
        text.Append(string.Join(", ", method.Parameters.Select(p => Parameter(p, shape))));
        return text.Append(')').ToString();
    }

    private static string Parameter(IParameterSymbol parameter, ReturnShape shape)
    {
        var type = AggregateSymbols.Display(parameter.Type);
        var attribute = shape.Kind == ReturnShapeKind.AsyncEnumerable
            && type == "global::" + ParameterBinder.CancellationTokenMetadataName
            && !parameter.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == ParameterBinder.EnumeratorCancellationAttributeMetadataName)
                ? "[global::" + ParameterBinder.EnumeratorCancellationAttributeMetadataName.Substring(0, ParameterBinder.EnumeratorCancellationAttributeMetadataName.Length - "Attribute".Length) + "] "
                : string.Empty;
        var modifier = parameter switch
        {
            { IsParams: true } => "params ",
            { RefKind: RefKind.In } => "in ",
            { RefKind: RefKind.Ref } => "ref ",
            { RefKind: RefKind.Out } => "out ",
            { RefKind: RefKind.None } => string.Empty,
            _ => "ref readonly ",
        };
        return attribute + modifier + type + " " + AggregateSymbols.Identifier(parameter.Name);
    }
}
