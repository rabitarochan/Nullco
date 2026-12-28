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
        string? dialectName = null,
        string? loggerFieldName = null,
        ReservedNames? reservedNames = null,
        RepositoryTypeShape typeShape = default)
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
            Diagnostics: diagnostics,
            // v3.3 PR#16 H-10: named connection / factory フラグを ConnectionResolution からそのまま運ぶ。
            // 後段 emit / routing 判定で参照される。
            NamedConnections: connection.Named.Length == 0 ? EquatableArray<ConnectionMember>.Empty : connection.Named,
            IsConnectionFactory: connection.IsFactory,
            // v3.3 PR#17 H-11: [NullcoLogger] field/property 名 (resolver で検出済、 null なら opt-out)。
            LoggerFieldName: loggerFieldName,
            ReservedNames: reservedNames,
            TypeShape: typeShape);
    }
}
