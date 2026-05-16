namespace Nullco.Models;

internal readonly record struct ConnectionResolution(
    string MemberName,
    string MemberKind,
    DiagnosticInfo? Diagnostic);
