using Nullco.Naming;
using Nullco.Parsing;

namespace Nullco.Models;

internal readonly record struct NullcoBuildOptions(
    string? DefaultDialect,
    string? NamingConvention,
    bool ConfigureAwait = false,
    // v3.0 H-7: MetadataReferenceScanner (D-5) で発見された TypeHandler の (TargetType, HandlerType) ペア。
    // Generator pipeline で Combine 後に設定される。 emit 時に対象 TargetType の binding/reader を handler 経由に切替。
    EquatableArray<TypeHandlerInfo> TypeHandlers = default,
    // v3.2 PR#13: Custom NamingConvention 指定 (MSBuild NullcoNamingConvention=Custom:Ns.Type) の解析結果。
    // null なら built-in 5 種、 値があれば runtime SQL 構築化経路に切替。
    string? CustomNamingConventionTypeName = null)
{
    public static NullcoBuildOptions Empty => new(null, null);

    public NamingConventionKind NamingConventionKind
        => Nullco.Naming.NamingConvention.Resolve(NamingConvention);

    public bool IsCustomNamingConvention => !string.IsNullOrEmpty(CustomNamingConventionTypeName);
}
