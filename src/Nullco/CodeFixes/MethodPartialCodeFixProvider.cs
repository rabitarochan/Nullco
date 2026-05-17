using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;

namespace Nullco.CodeFixes;

// v3.3 H-16: NULL001 (method must be partial) に対する quick fix。
// IDE (VS / Rider) で lightbulb から `partial` 修飾子を自動付与する導入導線として配布。
// Roslyn 標準パターン: [ExportCodeFixProvider] + [Shared] で MEF 経由でホスト側に発見させる。
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MethodPartialCodeFixProvider))]
[Shared]
public sealed class MethodPartialCodeFixProvider : CodeFixProvider
{
    private const string Title = "Make method partial";
    private const string EquivalenceKey = "MakePartialMethod";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } =
        ImmutableArray.Create("NULL001");

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var methodDecl = node.FirstAncestorOrSelf<MethodDeclarationSyntax>();
            if (methodDecl is null)
            {
                continue;
            }

            // 既に partial が付いていれば fix 不要 (NULL001 が出ていれば通常無いはずだが防御)
            if (methodDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: Title,
                    createChangedDocument: ct => AddPartialModifierAsync(context.Document, methodDecl, ct),
                    equivalenceKey: EquivalenceKey),
                diagnostic);
        }
    }

    private static async Task<Document> AddPartialModifierAsync(
        Document document,
        MethodDeclarationSyntax methodDecl,
        CancellationToken cancellationToken)
    {
        var editor = await DocumentEditor.CreateAsync(document, cancellationToken).ConfigureAwait(false);
        var newModifiers = methodDecl.Modifiers.Add(SyntaxFactory.Token(SyntaxKind.PartialKeyword));
        var newDecl = methodDecl.WithModifiers(newModifiers);
        editor.ReplaceNode(methodDecl, newDecl);
        return editor.GetChangedDocument();
    }
}
