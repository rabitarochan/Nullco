using Nullco.Models;

namespace Nullco.Parsing;

internal readonly record struct RawQueryMethod(
    string ContainingNamespace,
    string ContainingClassName,
    string ContainingAccessibility,
    int ContainingArity,
    QueryMethodModel Method,
    EquatableArray<DiagnosticInfo> BindDiagnostics,
    bool HasMethodLevelError,
    string? ContainingDialectName = null,
    string? QueryFilePath = null);
