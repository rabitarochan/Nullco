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

// v3.3 H-16: NULL002 (containing class must be partial) に対する quick fix。
// Method 側 (MethodPartialCodeFixProvider) と共に IDE 体験を整備する CodeFix。
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ClassPartialCodeFixProvider))]
[Shared]
public sealed class ClassPartialCodeFixProvider : CodeFixProvider
{
    private const string Title = "Make class partial";
    private const string EquivalenceKey = "MakePartialClass";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } =
        ImmutableArray.Create("NULL002");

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
            var classDecl = node.FirstAncestorOrSelf<ClassDeclarationSyntax>();
            if (classDecl is null)
            {
                continue;
            }

            if (classDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: Title,
                    createChangedDocument: ct => AddPartialModifierAsync(context.Document, classDecl, ct),
                    equivalenceKey: EquivalenceKey),
                diagnostic);
        }
    }

    private static async Task<Document> AddPartialModifierAsync(
        Document document,
        ClassDeclarationSyntax classDecl,
        CancellationToken cancellationToken)
    {
        var editor = await DocumentEditor.CreateAsync(document, cancellationToken).ConfigureAwait(false);
        var newModifiers = classDecl.Modifiers.Add(SyntaxFactory.Token(SyntaxKind.PartialKeyword));
        var newDecl = classDecl.WithModifiers(newModifiers);
        editor.ReplaceNode(classDecl, newDecl);
        return editor.GetChangedDocument();
    }
}
