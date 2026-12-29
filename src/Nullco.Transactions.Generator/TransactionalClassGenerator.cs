using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Nullco.Transactions.Generator;

/// <summary><c>[NullcoTransactional]</c> のメソッドを持つ class を包み、 transaction の中で呼び出す interface の実装を生成する。</summary>
[Generator(LanguageNames.CSharp)]
public sealed class TransactionalClassGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var classes = context.SyntaxProvider.ForAttributeWithMetadataName(
                TransactionalClass.AttributeName,
                predicate: static (_, _) => true,
                transform: TransactionalClassParser.Parse)
            .Where(static c => c is not null)
            .Select(static (c, _) => c!);

        // 診断は今の構文木に結び付ける必要があり、 編集のたびに変わる。 コードの出力とは分けて cache を保つ
        context.RegisterSourceOutput(
            classes.Select(static (c, _) => c.Diagnostics).Where(static d => d.Length > 0).Combine(context.CompilationProvider),
            static (output, pair) =>
            {
                foreach (var diagnostic in pair.Left)
                {
                    output.ReportDiagnostic(diagnostic.ToDiagnostic(pair.Right));
                }
            });

        context.RegisterSourceOutput(classes.Where(static c => c.Diagnostics.Length == 0), static (output, c) => output.AddSource(
            (c.Namespace.Length == 0 ? string.Empty : c.Namespace + ".") + c.Name + ".Transactional.g.cs",
            SourceText.From(TransactionalClassEmitter.Emit(c), Encoding.UTF8)));
    }
}
