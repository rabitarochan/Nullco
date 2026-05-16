namespace Nullco.Models;

internal readonly record struct RepositoryModel(
    string Namespace,
    string ClassName,
    string Accessibility,
    string ConnectionMemberName,
    string ConnectionMemberKind,
    string? DialectTypeName,
    EquatableArray<QueryMethodModel> Methods,
    EquatableArray<DiagnosticInfo> Diagnostics);
