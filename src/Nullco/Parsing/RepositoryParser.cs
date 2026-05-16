using Nullco.Models;
using System.Collections.Generic;

namespace Nullco.Parsing;

internal static class RepositoryParser
{
    public static RepositoryModel Build(
        string containingNamespace,
        string containingClassName,
        string containingAccessibility,
        ConnectionResolution connection,
        EquatableArray<QueryMethodModel> methods,
        EquatableArray<DiagnosticInfo> extraDiagnostics = default,
        string? dialectName = null)
    {
        var diags = new List<DiagnosticInfo>();
        if (connection.Diagnostic is { } d)
        {
            diags.Add(d);
        }
        for (var i = 0; i < extraDiagnostics.Length; i++)
        {
            diags.Add(extraDiagnostics[i]);
        }

        var diagnostics = diags.Count == 0
            ? EquatableArray<DiagnosticInfo>.Empty
            : new EquatableArray<DiagnosticInfo>(diags.ToArray());

        return new RepositoryModel(
            Namespace: containingNamespace,
            ClassName: containingClassName,
            Accessibility: containingAccessibility,
            ConnectionMemberName: connection.MemberName,
            ConnectionMemberKind: connection.MemberKind,
            DialectTypeName: string.IsNullOrEmpty(dialectName) ? null : dialectName,
            Methods: methods,
            Diagnostics: diagnostics);
    }
}
