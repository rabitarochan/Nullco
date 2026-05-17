namespace Nullco.Models;

internal readonly record struct RepositoryModel(
    string Namespace,
    string ClassName,
    string Accessibility,
    string ConnectionMemberName,
    string ConnectionMemberKind,
    string? DialectTypeName,
    EquatableArray<QueryMethodModel> Methods,
    EquatableArray<DiagnosticInfo> Diagnostics,
    // v3.3 PR#16 H-10: Repository 内の名前付き接続 (0 個以上)。 method 側 [NullcoUseConnection("name")] と突合。
    EquatableArray<ConnectionMember> NamedConnections = default,
    // v3.3 PR#16 H-10: default 接続メンバーが Func<DbConnection> factory かどうか。
    bool IsConnectionFactory = false,
    // v3.3 PR#17 H-11: [NullcoLogger] が付いた ILogger field/property 名。 null なら logging 経路を一切 emit しない。
    string? LoggerFieldName = null);
