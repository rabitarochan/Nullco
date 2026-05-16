using Nullco.Models;

namespace Nullco.Parsing;

internal readonly record struct RawQueryMethod(
    string ContainingNamespace,
    string ContainingClassName,
    string ContainingAccessibility,
    int ContainingArity,
    ConnectionResolution Connection,
    QueryMethodModel Method,
    EquatableArray<DiagnosticInfo> BindDiagnostics,
    bool HasMethodLevelError,
    string? ContainingDialectName = null);
