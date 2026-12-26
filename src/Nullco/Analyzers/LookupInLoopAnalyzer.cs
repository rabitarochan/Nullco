using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Nullco.Aggregates;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Analyzers;

/// <summary>
/// NULL022: ループの要素ごとに集約を 1 件ずつ読む呼び出し (N+1) を知らせる。
/// 再試行のループなどを誤って警告しないよう、 ID がループの変数から作られている場合だけを対象にする。
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LookupInLoopAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(NullcoDiagnostics.Null022LookupInLoop);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Analyze, OperationKind.Invocation);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!IsLookup(invocation.TargetMethod) || invocation.Arguments.FirstOrDefault(static a => a.Parameter?.Ordinal == 0) is not { } id)
        {
            return;
        }
        for (var current = invocation.Parent; current is not null; current = current.Parent)
        {
            ImmutableArray<ISymbol> variables;
            switch (current)
            {
                case ILoopOperation loop:
                    variables = loop.Locals.CastArray<ISymbol>();
                    break;
                case IAnonymousFunctionOperation lambda when IsCalledPerElement(lambda):
                    variables = lambda.Symbol.Parameters.CastArray<ISymbol>();
                    break;
                case IAnonymousFunctionOperation or ILocalFunctionOperation:
                    // いつ何回呼ばれるか分からない
                    return;
                default:
                    continue;
            }
            if (DependsOn(id.Value, variables, current))
            {
                context.ReportDiagnostic(Diagnostic.Create(NullcoDiagnostics.Null022LookupInLoop, invocation.Syntax.GetLocation(), invocation.TargetMethod.Name));
                return;
            }
        }
    }

    private static bool IsLookup(IMethodSymbol method)
    {
        if (method.Name is not ("FindById" or "FindByIdAsync" or "ExistsById" or "ExistsByIdAsync") || method.Parameters.IsEmpty)
        {
            return false;
        }
        var type = method.ContainingType;
        return AggregateSymbols.IsNullcoContract(type)
            || AggregateSymbols.IsAbstractionsType(type, "AggregateOperations")
            || type.AllInterfaces.Where(AggregateSymbols.IsNullcoContract)
                .SelectMany(i => i.GetMembers(method.Name))
                .Any(m => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(m), method));
    }

    /// <summary><c>Select</c> や <c>List.ForEach</c> のように、 要素ごとに呼ばれる lambda か。</summary>
    private static bool IsCalledPerElement(IAnonymousFunctionOperation lambda)
    {
        IOperation? parent = lambda.Parent;
        while (parent is IDelegateCreationOperation or IConversionOperation) parent = parent.Parent;
        return parent is IArgumentOperation { Parent: IInvocationOperation { TargetMethod: var method } }
            && method.ContainingType.ToDisplayString() is var type
            && ((type == "System.Linq.Enumerable" && method.Name is ("Select" or "SelectMany"))
                || (method.Name == "ForEach" && method.ContainingType.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.List<T>"));
    }

    /// <summary>値が <paramref name="variables"/> から作られているか。 ループの中で宣言された変数は、 初期値まで辿る。</summary>
    private static bool DependsOn(IOperation value, ImmutableArray<ISymbol> variables, IOperation scope)
    {
        foreach (var operation in value.DescendantsAndSelf())
        {
            ISymbol? symbol = operation switch
            {
                ILocalReferenceOperation local => local.Local,
                IParameterReferenceOperation parameter => parameter.Parameter,
                _ => null,
            };
            if (symbol is null)
            {
                continue;
            }
            if (variables.Contains(symbol, SymbolEqualityComparer.Default))
            {
                return true;
            }
            var declaration = scope.Descendants().OfType<IVariableDeclaratorOperation>().FirstOrDefault(d => SymbolEqualityComparer.Default.Equals(d.Symbol, symbol));
            // 宣言より前の変数だけを参照できるため、 辿る先は必ず尽きる
            if (declaration?.GetVariableInitializer()?.Value is { } initializer && !initializer.DescendantsAndSelf().Contains(operation)
                && DependsOn(initializer, variables, scope))
            {
                return true;
            }
        }
        return false;
    }
}
