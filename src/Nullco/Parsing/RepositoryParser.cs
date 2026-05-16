using Nullco.Models;

namespace Nullco.Parsing;

internal static class RepositoryParser
{
    public static RepositoryModel Build(
        string containingNamespace,
        string containingClassName,
        string containingAccessibility,
        ConnectionResolution connection,
        EquatableArray<QueryMethodModel> methods)
    {
        var diagnostics = connection.Diagnostic is { } d
            ? new EquatableArray<DiagnosticInfo>(new[] { d })
            : EquatableArray<DiagnosticInfo>.Empty;

        return new RepositoryModel(
            Namespace: containingNamespace,
            ClassName: containingClassName,
            Accessibility: containingAccessibility,
            ConnectionMemberName: connection.MemberName,
            ConnectionMemberKind: connection.MemberKind,
            DialectTypeName: null,
            Methods: methods,
            Diagnostics: diagnostics);
    }
}
