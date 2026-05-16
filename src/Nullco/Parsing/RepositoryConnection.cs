using Nullco.Models;

namespace Nullco.Parsing;

internal readonly record struct RepositoryConnection(
    string ContainingNamespace,
    string ContainingClassName,
    int ContainingArity,
    ConnectionResolution Resolution);
