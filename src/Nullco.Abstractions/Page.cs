// Nullco v3.0 (H-12): Page<T> は Nullco generator が source emit する型から、
// Nullco.Abstractions アセンブリ提供の runtime 型に移行された。
// 生成コードは `global::Nullco.Abstractions.Page<T>` をフルパスで参照する。

namespace Nullco.Abstractions;

public sealed record Page<T>(
    global::System.Collections.Generic.IReadOnlyList<T> Items,
    int TotalCount,
    int? PageSize,
    int? PageIndex);
