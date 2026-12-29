using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Nullco.Transactions.Generator;

/// <summary>属性を付けたのに transaction が始まらない使い方を知らせる。 NLT004 は同じ class の中の呼び出し、 NLT005 は包む前の class の使用。</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TransactionUsageAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(TransactionDiagnostics.CalledWithoutTransaction, TransactionDiagnostics.UsedWithoutWrapper);

    public override void Initialize(AnalysisContext context)
    {
        // 生成したコードは正しい使い方なので調べない
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName(TransactionalClass.AttributeName) is null)
            {
                return;
            }
            var cache = new ConcurrentDictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
            bool IsTransactional(ITypeSymbol? type)
                => type is INamedTypeSymbol { TypeKind: TypeKind.Class } named && cache.GetOrAdd(named, static t => TransactionalClass.TransactionalMethods(t).Any());

            start.RegisterSymbolStartAction(c =>
            {
                if (IsTransactional((INamedTypeSymbol)c.Symbol)) AnalyzeCallsInside(c);
            }, SymbolKind.NamedType);
            start.RegisterSymbolAction(c => AnalyzeConstructor(c, IsTransactional), SymbolKind.Method);
            start.RegisterOperationAction(c => AnalyzeRegistration(c, IsTransactional), OperationKind.Invocation);
            start.RegisterOperationAction(c => AnalyzeConversion(c, IsTransactional), OperationKind.Conversion);
        });
    }

    private readonly record struct Call(ISymbol Caller, IMethodSymbol Target, IOperation Operation);

    private static void AnalyzeCallsInside(SymbolStartAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var calls = new ConcurrentBag<Call>();
        var starters = new ConcurrentDictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
        context.RegisterOperationAction(c =>
        {
            var target = c.Operation is IInvocationOperation invocation ? invocation.TargetMethod : ((IMethodReferenceOperation)c.Operation).Method;
            if (IsManager(target.ContainingType))
            {
                // どこまでが transaction の中かは追わず、 自分で開始しているメソッドでは知らせない
                if (target.Name is "Begin" or "BeginAsync") starters[c.ContainingSymbol] = true;
            }
            else if (SymbolEqualityComparer.Default.Equals(target.ContainingType, type)
                && SymbolEqualityComparer.Default.Equals(c.ContainingSymbol.ContainingType, type)
                && !IsPassedToManager(c.Operation))
            {
                calls.Add(new Call(c.ContainingSymbol, target.OriginalDefinition, c.Operation));
            }
        }, OperationKind.Invocation, OperationKind.MethodReference);

        context.RegisterSymbolEndAction(end =>
        {
            // transaction の外で動きうるメソッド。 private なメソッドは、 そこから呼ばれるときだけ加える
            var outside = new HashSet<ISymbol>(calls.Select(static c => c.Caller).Where(static c => !IsPrivate(c)), SymbolEqualityComparer.Default);
            bool IsOutside(Call call) => outside.Contains(call.Caller) && !IsTransactional(call.Caller) && !starters.ContainsKey(call.Caller);
            while (calls.Where(c => IsOutside(c) && IsPrivate(c.Target)).Count(c => outside.Add(c.Target)) > 0)
            {
            }
            foreach (var call in calls.Where(c => IsOutside(c) && IsTransactional(c.Target)))
            {
                end.ReportDiagnostic(Diagnostic.Create(TransactionDiagnostics.CalledWithoutTransaction, call.Operation.Syntax.GetLocation(), call.Target.Name, call.Caller.Name));
            }
        });
    }

    private static bool IsTransactional(ISymbol symbol) => symbol is IMethodSymbol method && TransactionalClass.FindAttribute(method) is not null;

    private static bool IsPrivate(ISymbol symbol)
        => symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Private };

    private static bool IsManager(ITypeSymbol? type) => type?.ToDisplayString() == TransactionalClass.ManagerName;

    private static bool IsPassedToManager(IOperation operation)
    {
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is IInvocationOperation invocation && IsManager(invocation.TargetMethod.ContainingType)) return true;
        }
        return false;
    }

    private static void AnalyzeConstructor(SymbolAnalysisContext context, System.Func<ITypeSymbol?, bool> isTransactional)
    {
        if (context.Symbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
        {
            return;
        }
        foreach (var parameter in constructor.Parameters.Where(p => isTransactional(p.Type)))
        {
            Report(context.ReportDiagnostic, parameter.Locations.FirstOrDefault(), (INamedTypeSymbol)parameter.Type, "take '" + InterfaceName((INamedTypeSymbol)parameter.Type) + "' instead");
        }
    }

    private static void AnalyzeRegistration(OperationAnalysisContext context, System.Func<ITypeSymbol?, bool> isTransactional)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod.ContainingNamespace?.ToDisplayString().StartsWith(TransactionalClass.InjectionNamespace, System.StringComparison.Ordinal) != true)
        {
            return;
        }
        var types = invocation.TargetMethod.TypeArguments.Concat(invocation.Arguments.Select(static a => a.Value).OfType<ITypeOfOperation>().Select(static t => t.TypeOperand));
        if (types.FirstOrDefault(isTransactional) is INamedTypeSymbol type)
        {
            Report(context.ReportDiagnostic, invocation.Syntax.GetLocation(), type, "register it with services." + TransactionalClass.RegistrationName(type) + "() and resolve '" + InterfaceName(type) + "'");
        }
    }

    private static void AnalyzeConversion(OperationAnalysisContext context, System.Func<ITypeSymbol?, bool> isTransactional)
    {
        var conversion = (IConversionOperation)context.Operation;
        if (conversion.Operand.Type is INamedTypeSymbol type
            && conversion.Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } target
            && isTransactional(type)
            && TransactionalClass.Interfaces(type).Contains(target, SymbolEqualityComparer.Default))
        {
            Report(context.ReportDiagnostic, conversion.Syntax.GetLocation(), type, "wrap it in " + TransactionalClass.Name(type) + "Transactional before using it as '" + target.Name + "'");
        }
    }

    private static string InterfaceName(INamedTypeSymbol type)
        => TransactionalClass.DirectInterfaces(TransactionalClass.Interfaces(type)).FirstOrDefault()?.Name ?? "its interface";

    private static void Report(System.Action<Diagnostic> report, Location? location, INamedTypeSymbol type, string advice)
        => report(Diagnostic.Create(TransactionDiagnostics.UsedWithoutWrapper, location, type.Name, advice));
}
