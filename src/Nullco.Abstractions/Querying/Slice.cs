using System;
using System.Collections.Generic;

namespace Nullco.Abstractions;

/// <summary>総件数を数えないページ。 1 件余分に読むことで <see cref="HasNext"/> だけを判定する。</summary>
public sealed record Slice<T>(
    IReadOnlyList<T> Items,
    int PageIndex,
    int PageSize,
    bool HasNext)
{
    public bool HasPrevious => PageIndex > 0;

    public Slice<TResult> Map<TResult>(Func<T, TResult> selector)
    {
        var mapped = new List<TResult>(Items.Count);
        foreach (var item in Items)
        {
            mapped.Add(selector(item));
        }
        return new Slice<TResult>(mapped, PageIndex, PageSize, HasNext);
    }
}
