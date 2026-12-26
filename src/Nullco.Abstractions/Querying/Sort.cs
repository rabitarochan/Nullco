using System;
using System.Collections.Generic;

namespace Nullco.Abstractions;

public enum SortDirection
{
    Ascending,
    Descending,
}

public enum NullHandling
{
    /// <summary>DB の既定順。</summary>
    Native,
    NullsFirst,
    NullsLast,
}

/// <summary>ソートキー 1 つ。 <paramref name="Property"/> は CLR プロパティ名 (埋め込みは <c>Address.City</c>)。</summary>
public sealed record SortOrder(
    string Property,
    SortDirection Direction = SortDirection.Ascending,
    bool IgnoreCase = false,
    NullHandling NullHandling = NullHandling.Native);

/// <summary>immutable なソート条件。 プロパティ名は mapping に照合されるため、 任意の SQL 断片は渡せない。</summary>
public sealed class Sort
{
    private readonly SortOrder[] _orders;

    private Sort(SortOrder[] orders) => _orders = orders;

    public static Sort Unsorted { get; } = new(Array.Empty<SortOrder>());

    public IReadOnlyList<SortOrder> Orders => _orders;

    public bool IsSorted => _orders.Length > 0;

    /// <summary>指定プロパティの昇順。</summary>
    public static Sort By(params string[] properties)
        => By(SortDirection.Ascending, properties);

    public static Sort By(SortDirection direction, params string[] properties)
    {
        var orders = new SortOrder[properties.Length];
        for (var i = 0; i < properties.Length; i++)
        {
            orders[i] = new SortOrder(properties[i], direction);
        }
        return new Sort(orders);
    }

    public static Sort By(params SortOrder[] orders) => new((SortOrder[])orders.Clone());

    /// <summary>全キーを昇順にした Sort を返す。</summary>
    public Sort Ascending() => WithDirection(SortDirection.Ascending);

    /// <summary>全キーを降順にした Sort を返す。</summary>
    public Sort Descending() => WithDirection(SortDirection.Descending);

    /// <summary>後続のソートキーを連結する。</summary>
    public Sort And(Sort other)
    {
        var merged = new SortOrder[_orders.Length + other._orders.Length];
        _orders.CopyTo(merged, 0);
        other._orders.CopyTo(merged, _orders.Length);
        return new Sort(merged);
    }

    private Sort WithDirection(SortDirection direction)
        => new(Array.ConvertAll(_orders, o => o with { Direction = direction }));
}
