using Nullco.Models;

namespace Nullco.Parsing;

internal readonly record struct RepositoryConnection(
    string ContainingNamespace,
    string ContainingClassName,
    RepositoryTypeShape ContainingShape,
    ConnectionResolution Resolution,
    // v3.3 PR#17 H-11: [NullcoLogger] が付いた field/property 名 (型は ILogger / ILogger<T>)。 null なら logging emit しない。
    string? LoggerFieldName = null,
    ReservedNames? ReservedNames = null);
