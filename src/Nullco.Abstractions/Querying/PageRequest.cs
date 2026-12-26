using System;

namespace Nullco.Abstractions;

/// <summary>ページ指定。 Spring Data の <c>Pageable</c> に相当する。 <see cref="PageIndex"/> は 0 始まり。</summary>
public sealed record PageRequest
{
    public PageRequest(int pageIndex, int pageSize, Sort? sort = null)
    {
        if (pageIndex < 0) throw new ArgumentOutOfRangeException(nameof(pageIndex), "PageIndex must not be negative.");
        if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize), "PageSize must be at least 1.");
        PageIndex = pageIndex;
        PageSize = pageSize;
        Sort = sort ?? Sort.Unsorted;
    }

    public int PageIndex { get; }

    public int PageSize { get; }

    public Sort Sort { get; }

    public long Offset => (long)PageIndex * PageSize;

    public static PageRequest Of(int pageIndex, int pageSize, Sort? sort = null) => new(pageIndex, pageSize, sort);

    public PageRequest Next() => new(PageIndex + 1, PageSize, Sort);
}

/// <summary>query method の引数で動的に件数を制限する。</summary>
public readonly record struct Limit
{
    public Limit(int max)
    {
        if (max < 1) throw new ArgumentOutOfRangeException(nameof(max), "Limit must be at least 1.");
        Max = max;
    }

    public int Max { get; }

    public static Limit Of(int max) => new(max);
}
