using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Nullco.Transactions.Generator;

/// <summary>NLT005: transaction を開始しない本体のメソッドを、 直接呼ぶコードを知らせる。</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BodyCallAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(TransactionDiagnostics.BodyCalledDirectly);

    public override void Initialize(AnalysisContext context)
    {
        // 生成した呼び出しは正しい使い方なので調べない
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(
            static c => Analyze(c, ((IInvocationOperation)c.Operation).TargetMethod),
            OperationKind.Invocation);
        context.RegisterOperationAction(
            static c => Analyze(c, ((IMethodReferenceOperation)c.Operation).Method),
            OperationKind.MethodReference);
    }

    private static void Analyze(OperationAnalysisContext context, IMethodSymbol target)
    {
        var body = target.OriginalDefinition;
        // 本体からの再帰は、 既に transaction の中にいる
        if (!body.Name.EndsWith("Core", System.StringComparison.Ordinal) && !body.Name.EndsWith("CoreAsync", System.StringComparison.Ordinal)
            || SymbolEqualityComparer.Default.Equals(context.ContainingSymbol.OriginalDefinition, body))
        {
            return;
        }
        var method = body.ContainingType.GetMembers().OfType<IMethodSymbol>()
            .FirstOrDefault(m => TransactionalMethod.IsBodyOf(body, m) && TransactionalMethod.FindAttribute(m) is not null);
        if (method is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(TransactionDiagnostics.BodyCalledDirectly, context.Operation.Syntax.GetLocation(), body.Name, method.Name));
        }
    }
}
