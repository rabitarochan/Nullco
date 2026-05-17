using Nullco.Naming;
using Nullco.Parsing;

namespace Nullco.Models;

internal readonly record struct NullcoBuildOptions(
    string? DefaultDialect,
    string? NamingConvention,
    bool ConfigureAwait = false,
    // v3.0 H-7: MetadataReferenceScanner (D-5) で発見された TypeHandler の (TargetType, HandlerType) ペア。
    // Generator pipeline で Combine 後に設定される。 emit 時に対象 TargetType の binding/reader を handler 経由に切替。
    EquatableArray<TypeHandlerInfo> TypeHandlers = default)
{
    public static NullcoBuildOptions Empty => new(null, null);

    public NamingConventionKind NamingConventionKind
        => Nullco.Naming.NamingConvention.Resolve(NamingConvention);
}
