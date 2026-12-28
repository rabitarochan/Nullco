using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nullco.Parsing;

/// <summary>
/// 式を、 生成コードの中でも同じ意味になるように書き直す。 生成コードには元の file の <c>using</c> が無く、 local 変数もあるため、
/// 型名を完全名に、 メンバーを <c>this.</c> か型名付きに、 拡張メソッドを static メソッドの呼び出しに変える。
/// </summary>
internal sealed class ExpressionQualifier(SemanticModel model) : CSharpSyntaxRewriter
{
    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat;

    /// <summary>参照した引数と、 式の中で宣言した名前。</summary>
    public HashSet<string> CapturedNames { get; } = new(System.StringComparer.Ordinal);

    /// <summary>参照した型の完全名 (<c>global::</c> は付かない)。</summary>
    public HashSet<string> TypeNames { get; } = new(System.StringComparer.Ordinal);

    /// <summary>式を書き直し、 改行と comment を除いて 1 行にする。</summary>
    public string Qualify(ExpressionSyntax expression)
    {
        var qualified = Visit(expression)!;
        // 行の途中の空白は前の token の後ろに付くため、 token の前にあるのは字下げか comment だけ
        return qualified.ReplaceTokens(qualified.DescendantTokens(), static (_, token) => token
            .WithLeadingTrivia()
            .WithTrailingTrivia(token.TrailingTrivia.All(static t => t.IsKind(SyntaxKind.WhitespaceTrivia)) ? token.TrailingTrivia : SyntaxFactory.TriviaList(SyntaxFactory.Space)))
            .ToFullString().Trim();
    }

    public static bool IsReducedAfterConditionalAccess(InvocationExpressionSyntax node, SemanticModel model)
        => model.GetSymbolInfo(node).Symbol is IMethodSymbol { ReducedFrom: not null }
            && (node.Expression is MemberBindingExpressionSyntax
                || (node.Expression is MemberAccessExpressionSyntax access && StartsWithBinding(access.Expression)));

    private static bool StartsWithBinding(ExpressionSyntax expression) => expression switch
    {
        MemberBindingExpressionSyntax or ElementBindingExpressionSyntax => true,
        MemberAccessExpressionSyntax access => StartsWithBinding(access.Expression),
        InvocationExpressionSyntax invocation => StartsWithBinding(invocation.Expression),
        ElementAccessExpressionSyntax element => StartsWithBinding(element.Expression),
        PostfixUnaryExpressionSyntax postfix => StartsWithBinding(postfix.Operand),
        _ => false,
    };

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) => VisitName(node, node.Identifier.Text);

    public override SyntaxNode? VisitGenericName(GenericNameSyntax node)
    {
        var visited = (GenericNameSyntax)base.VisitGenericName(node)!;
        return VisitName(node, visited.WithoutTrivia().ToFullString()) is var name && name == (SyntaxNode)node ? visited : name;
    }

    public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node)
        => model.GetSymbolInfo(node).Symbol is INamedTypeSymbol type ? TypeName(type, node) : base.VisitQualifiedName(node);

    public override SyntaxNode? VisitAliasQualifiedName(AliasQualifiedNameSyntax node)
        => model.GetSymbolInfo(node).Symbol is INamedTypeSymbol type ? TypeName(type, node) : base.VisitAliasQualifiedName(node);

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        => model.GetSymbolInfo(node).Symbol is INamedTypeSymbol type ? TypeName(type, node) : base.VisitMemberAccessExpression(node);

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        if (node.Expression is not MemberAccessExpressionSyntax access || model.GetSymbolInfo(node).Symbol is not IMethodSymbol { ReducedFrom: { } method })
        {
            return base.VisitInvocationExpression(node);
        }
        var receiver = (ExpressionSyntax)Visit(access.Expression)!;
        var name = access.Name is GenericNameSyntax generic ? (SimpleNameSyntax)base.VisitGenericName(generic)! : access.Name;
        var arguments = (ArgumentListSyntax)Visit(node.ArgumentList)!;
        var separated = arguments.Arguments.Insert(0, SyntaxFactory.Argument(receiver.WithoutTrivia()));
        if (separated.SeparatorCount > 0)
        {
            var separator = separated.GetSeparator(0);
            separated = separated.ReplaceSeparator(separator, separator.WithTrailingTrivia(SyntaxFactory.Space));
        }
        return SyntaxFactory.InvocationExpression(
            SyntaxFactory.ParseExpression(Display(method.ContainingType) + "." + name.WithoutTrivia().ToFullString()),
            arguments.WithArguments(separated)).WithTriviaFrom(node);
    }

    public override SyntaxNode? VisitParameter(ParameterSyntax node)
    {
        CapturedNames.Add(node.Identifier.ValueText);
        return base.VisitParameter(node);
    }

    private SyntaxNode VisitName(SimpleNameSyntax node, string text)
    {
        if (IsNameOnly(node))
        {
            return node;
        }
        var info = model.GetSymbolInfo(node);
        switch (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())
        {
            case INamedTypeSymbol type:
                return TypeName(type, node);
            case IParameterSymbol parameter:
                CapturedNames.Add(parameter.Name);
                return node;
            case ISymbol member when member is IFieldSymbol or IPropertySymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary }:
                var owner = member.IsStatic ? Display(member.ContainingType) : "this";
                return SyntaxFactory.ParseExpression(owner + "." + text).WithTriviaFrom(node);
            default:
                return node;
        }
    }

    /// <summary><c>a.Name</c>、 <c>name: value</c>、 <c>{ Name = value }</c> のように、 前後から意味が決まる名前か。</summary>
    private static bool IsNameOnly(SimpleNameSyntax node) => node.Parent switch
    {
        MemberAccessExpressionSyntax access => access.Name == node,
        MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax => true,
        AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment => assignment.Left == node,
        _ => false,
    };

    private SyntaxNode TypeName(INamedTypeSymbol type, SyntaxNode node)
    {
        var name = Display(type);
        return (SyntaxFacts.IsInTypeOnlyContext((ExpressionSyntax)node)
            ? SyntaxFactory.ParseTypeName(name)
            : SyntaxFactory.ParseExpression(name)).WithTriviaFrom(node);
    }

    private string Display(INamedTypeSymbol type)
    {
        Collect(type);
        return type.ToDisplayString(TypeFormat);
    }

    private void Collect(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            Collect(array.ElementType);
        }
        if (type is not INamedTypeSymbol named)
        {
            return;
        }
        if (named.SpecialType == SpecialType.None && !named.IsGenericType)
        {
            TypeNames.Add(named.ToDisplayString(TypeFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted)));
        }
        foreach (var argument in named.TypeArguments)
        {
            Collect(argument);
        }
    }
}
