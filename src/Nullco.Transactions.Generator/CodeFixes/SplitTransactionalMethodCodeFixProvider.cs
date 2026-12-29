using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace Nullco.Transactions.Generator.CodeFixes;

/// <summary>NLT001: 普通のメソッドを、 partial の宣言と本体のメソッドに分ける。 型も partial にする。</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(SplitTransactionalMethodCodeFixProvider))]
[Shared]
public sealed class SplitTransactionalMethodCodeFixProvider : CodeFixProvider
{
    private const string Title = "Split into a partial method and its body";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create("NLT001");

    // 1 つの型の複数のメソッドを同時に直すと、 型への変更が衝突する
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var method = root?.FindNode(context.Span).FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (method?.Parent is not TypeDeclarationSyntax || (method.Body is null && method.ExpressionBody is null))
        {
            return;
        }
        context.RegisterCodeFix(
            CodeAction.Create(Title, _ => Task.FromResult(context.Document.WithSyntaxRoot(Split(root!, method))), equivalenceKey: Title),
            context.Diagnostics);
    }

    private static SyntaxNode Split(SyntaxNode root, MethodDeclarationSyntax method)
    {
        var type = (TypeDeclarationSyntax)method.Parent!;
        var declaration = method
            .WithModifiers(AddPartial(SyntaxFactory.TokenList(method.Modifiers.Where(static m => !m.IsKind(SyntaxKind.AsyncKeyword) && !m.IsKind(SyntaxKind.PartialKeyword)))))
            .WithBody(null)
            .WithExpressionBody(null)
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken).WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed))
            .WithAdditionalAnnotations(Formatter.Annotation);

        var kept = method.Modifiers
            .Where(static m => m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.AsyncKeyword) || m.IsKind(SyntaxKind.UnsafeKeyword))
            .Select(static m => SyntaxFactory.Token(m.Kind()));
        var parameters = method.ParameterList.ReplaceNodes(
            method.ParameterList.Parameters,
            static (_, p) => p.WithDefault(null).WithAttributeLists(default));
        var body = method
            .WithAttributeLists(default)
            .WithModifiers(SyntaxFactory.TokenList(new[] { SyntaxFactory.Token(SyntaxKind.PrivateKeyword) }.Concat(kept)))
            .WithIdentifier(SyntaxFactory.Identifier(TransactionalMethod.BodyName(method.Identifier.ValueText)))
            .WithParameterList(parameters)
            .WithLeadingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed)
            .WithAdditionalAnnotations(Formatter.Annotation);

        var index = type.Members.IndexOf(method);
        SyntaxNode replaced = type.WithMembers(type.Members.RemoveAt(index).InsertRange(index, [declaration, body]));
        SyntaxNode original = type;
        for (var current = type; current is not null; current = current.Parent as TypeDeclarationSyntax)
        {
            if (current != type)
            {
                replaced = current.ReplaceNode(original, replaced);
                original = current;
            }
            var declared = (TypeDeclarationSyntax)replaced;
            if (!declared.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                replaced = AddPartial(declared);
            }
        }
        return root.ReplaceNode(original, replaced);
    }

    private static TypeDeclarationSyntax AddPartial(TypeDeclarationSyntax type)
    {
        if (type.Modifiers.Any())
        {
            return (TypeDeclarationSyntax)type.WithModifiers(AddPartial(type.Modifiers));
        }
        // 修飾子が無ければ、 class の前の改行や comment を partial の前へ移す
        var trivia = type.Keyword.LeadingTrivia;
        return (TypeDeclarationSyntax)type.WithKeyword(type.Keyword.WithLeadingTrivia())
            .WithModifiers(SyntaxFactory.TokenList(SyntaxFactory.Token(trivia, SyntaxKind.PartialKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space))));
    }

    private static SyntaxTokenList AddPartial(SyntaxTokenList modifiers)
        => modifiers.Add(SyntaxFactory.Token(SyntaxFactory.TriviaList(), SyntaxKind.PartialKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space)));
}
