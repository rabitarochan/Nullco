// Nullco v3.0 (H-12): Page<T> は Nullco generator が source emit する型から、
// Nullco.Abstractions アセンブリ提供の runtime 型に移行された。
// 生成コードは `global::Nullco.Abstractions.Page<T>` をフルパスで参照する。

namespace Nullco.Abstractions;

public sealed record Page<T>(
    global::System.Collections.Generic.IReadOnlyList<T> Items,
    int TotalCount,
    int? PageSize,
    int? PageIndex)
{
    /// <summary>総ページ数。 <see cref="PageSize"/> が無い場合は全件が 1 ページに入っているとみなす。</summary>
    public int TotalPages => PageSize is { } size && size > 0 ? (int)(((long)TotalCount + size - 1) / size) : 1;

    public bool HasNext => (PageIndex ?? 0) + 1 < TotalPages;

    public bool HasPrevious => (PageIndex ?? 0) > 0;

    public Page<TResult> Map<TResult>(global::System.Func<T, TResult> selector)
    {
        var mapped = new global::System.Collections.Generic.List<TResult>(Items.Count);
        foreach (var item in Items)
        {
            mapped.Add(selector(item));
        }
        return new Page<TResult>(mapped, TotalCount, PageSize, PageIndex);
    }
}
