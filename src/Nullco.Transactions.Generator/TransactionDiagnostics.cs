using Microsoft.CodeAnalysis;

namespace Nullco.Transactions.Generator;

internal static class TransactionDiagnostics
{
    private const string Category = "Nullco.Transactions";

    public static readonly DiagnosticDescriptor CannotWrap = Error(
        "NLT001",
        "Class with transactional methods cannot be wrapped",
        "'{0}' cannot be wrapped in a transaction: {1}");

    public static readonly DiagnosticDescriptor NotAnInterfaceMethod = Error(
        "NLT002",
        "Transactional method is not called through an interface",
        "'{0}' cannot be transactional because it does not implement a method of an interface of '{1}'; add it to the interface, or call DbTransactionManager.RunAsync");

    public static readonly DiagnosticDescriptor EndUnknown = Error(
        "NLT003",
        "Method does not end when its transaction should",
        "'{0}' cannot be transactional: {1}");

    public static readonly DiagnosticDescriptor CalledWithoutTransaction = Warning(
        "NLT004",
        "Transactional method is called inside its class without a transaction",
        "This call to '{0}' does not start a transaction because it stays inside the class; make '{1}' transactional, or use DbTransactionManager.RunAsync(() => {0}(...))");

    public static readonly DiagnosticDescriptor UsedWithoutWrapper = Warning(
        "NLT005",
        "Class with transactional methods is used without its transactions",
        "'{0}' used directly does not start transactions; {1}");

    public static readonly DiagnosticDescriptor NotAnException = Error(
        "NLT006",
        "NoRollbackFor contains a type that is not an exception",
        "'{0}' in NoRollbackFor is not an exception type");

    private static DiagnosticDescriptor Error(string id, string title, string message)
        => new(id, title, message, Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static DiagnosticDescriptor Warning(string id, string title, string message)
        => new(id, title, message, Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);
}
