using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Nullco.Transactions.Generator;

/// <summary><c>[NullcoTransactional]</c> が付いた partial メソッドに、 transaction の開始と commit を実装する。</summary>
[Generator(LanguageNames.CSharp)]
public sealed class TransactionalMethodGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var methods = context.SyntaxProvider.ForAttributeWithMetadataName(
            TransactionalMethod.AttributeName,
            predicate: static (node, _) => node is MethodDeclarationSyntax,
            transform: TransactionalMethodParser.Parse);

        // 診断は今の構文木に結び付ける必要があり、 編集のたびに変わる。 コードの出力とは分けて cache を保つ
        context.RegisterSourceOutput(
            methods.Select(static (m, _) => m.Diagnostics).Where(static d => d.Length > 0).Combine(context.CompilationProvider),
            static (output, pair) =>
            {
                foreach (var diagnostic in pair.Left)
                {
                    output.ReportDiagnostic(diagnostic.ToDiagnostic(pair.Right));
                }
            });

        var types = methods
            .Where(static m => m.Diagnostics.Length == 0)
            .Collect()
            .SelectMany(static (all, _) => all
                .GroupBy(static m => (m.Namespace, m.TypeName))
                .Select(static g => new Models.EquatableArray<TransactionalMethodModel>(g.ToArray())));

        context.RegisterSourceOutput(types, static (output, type) =>
        {
            var first = type[0];
            output.AddSource(
                (first.Namespace.Length == 0 ? string.Empty : first.Namespace + ".") + first.TypeName + ".Transactions.g.cs",
                SourceText.From(TransactionalMethodEmitter.Emit(type.ToArray()), Encoding.UTF8));
        });
    }
}
