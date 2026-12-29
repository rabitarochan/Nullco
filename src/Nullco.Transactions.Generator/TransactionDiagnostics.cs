using Microsoft.CodeAnalysis;

namespace Nullco.Transactions.Generator;

internal static class TransactionDiagnostics
{
    private const string Category = "Nullco.Transactions";

    public static readonly DiagnosticDescriptor MustBePartial = Error(
        "NLT001",
        "Transactional method must be a partial method without a body",
        "'{0}' must be a partial method without a body; move the body to a method named '{1}'");

    public static readonly DiagnosticDescriptor BodyNotFound = Error(
        "NLT002",
        "Body of a transactional method not found",
        "'{0}' has no body; write it as 'private {1}'");

    public static readonly DiagnosticDescriptor ManagerUnresolved = Error(
        "NLT003",
        "DbTransactionManager cannot be determined",
        "Cannot determine which DbTransactionManager '{0}' uses: {1}");

    public static readonly DiagnosticDescriptor EndUnknown = Error(
        "NLT004",
        "Method does not end when its transaction should",
        "'{0}' cannot be transactional: {1}");

    public static readonly DiagnosticDescriptor BodyCalledDirectly = new(
        "NLT005",
        "Body of a transactional method is called directly",
        "'{0}' runs without the transaction of '{1}'; call '{1}' instead",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NotAnException = Error(
        "NLT006",
        "NoRollbackFor contains a type that is not an exception",
        "'{0}' in NoRollbackFor is not an exception type");

    private static DiagnosticDescriptor Error(string id, string title, string message)
        => new(id, title, message, Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
