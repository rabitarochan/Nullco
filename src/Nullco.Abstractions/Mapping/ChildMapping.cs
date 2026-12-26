using System;
using System.Collections.Generic;

namespace Nullco.Abstractions;

/// <summary>親コレクション内の要素。 <see cref="Key"/> は List の index または Map の key、 それ以外では <c>null</c>。</summary>
public readonly record struct ChildItem<TChild>(object? Key, TChild Value);

/// <summary>集約内の 1-1 / 1-n 関連。</summary>
public abstract class ChildMapping<TParent>
    where TParent : class
{
    private protected ChildMapping()
    {
    }

    internal abstract ChildPlan<TParent> CreatePlan(OwnerPlan owner, RelationalDialect dialect);
}

public sealed class ChildMapping<TParent, TChild>(
    EntityMapping<TChild> entity,
    ColumnCodec? keyCodec,
    string? idColumn,
    string? keyColumn,
    bool isReadOnly,
    Func<TParent, List<ChildItem<TChild>>> getItems,
    Func<TParent, List<ChildItem<TChild>>, TParent> setItems) : ChildMapping<TParent>
    where TParent : class
    where TChild : class
{
    internal EntityMapping<TChild> Entity { get; } = entity;

    internal ColumnCodec? KeyCodec { get; } = keyCodec;

    internal string? IdColumn { get; } = idColumn;

    internal string? KeyColumn { get; } = keyColumn;

    internal bool IsReadOnly { get; } = isReadOnly;

    internal List<ChildItem<TChild>> GetItems(TParent parent) => getItems(parent);

    internal TParent SetItems(TParent parent, List<ChildItem<TChild>> items) => setItems(parent, items);

    internal override ChildPlan<TParent> CreatePlan(OwnerPlan owner, RelationalDialect dialect)
        => new ChildPlan<TParent, TChild>(this, owner, dialect);
}

/// <summary>生成コードがコレクション型の差を吸収するための helper。</summary>
public static class ChildItems
{
    /// <summary>List の index を key に使う codec。</summary>
    public static ColumnCodec IndexCodec => ColumnCodec.Int32;

    public static List<ChildItem<T>> FromSingle<T>(T? value)
        where T : class
        => value is null ? new List<ChildItem<T>>() : new List<ChildItem<T>> { new(null, value) };

    public static List<ChildItem<T>> FromList<T>(IEnumerable<T>? values)
    {
        var items = new List<ChildItem<T>>();
        if (values is not null)
        {
            foreach (var value in values)
            {
                items.Add(new ChildItem<T>(items.Count, value));
            }
        }
        return items;
    }

    public static List<ChildItem<T>> FromSet<T>(IEnumerable<T>? values)
    {
        var items = new List<ChildItem<T>>();
        if (values is not null)
        {
            foreach (var value in values)
            {
                items.Add(new ChildItem<T>(null, value));
            }
        }
        return items;
    }

    public static List<ChildItem<T>> FromMap<TKey, T>(IEnumerable<KeyValuePair<TKey, T>>? values)
    {
        var items = new List<ChildItem<T>>();
        if (values is not null)
        {
            foreach (var pair in values)
            {
                items.Add(new ChildItem<T>(pair.Key, pair.Value));
            }
        }
        return items;
    }

    public static T? ToSingle<T>(List<ChildItem<T>> items)
        where T : class
        => items.Count switch
        {
            0 => null,
            1 => items[0].Value,
            _ => throw new IncorrectResultSizeException($"Expected at most one '{typeof(T).Name}' row for a one-to-one relation but found {items.Count}."),
        };

    public static List<T> ToList<T>(List<ChildItem<T>> items) => items.ConvertAll(static i => i.Value);

    public static T[] ToArray<T>(List<ChildItem<T>> items) => ToList(items).ToArray();

    public static HashSet<T> ToHashSet<T>(List<ChildItem<T>> items) => new(ToList(items));

    public static Dictionary<TKey, T> ToDictionary<TKey, T>(List<ChildItem<T>> items)
        where TKey : notnull
    {
        var map = new Dictionary<TKey, T>(items.Count);
        foreach (var item in items)
        {
            map.Add((TKey)item.Key!, item.Value);
        }
        return map;
    }

    /// <summary>setter の無いコレクションの中身を入れ替える。</summary>
    public static void Refill<T>(object? collection, List<ChildItem<T>> items)
    {
        var target = (ICollection<T>)collection!;
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item.Value);
        }
    }

    public static void RefillMap<TKey, T>(object? map, List<ChildItem<T>> items)
    {
        var target = (IDictionary<TKey, T>)map!;
        target.Clear();
        foreach (var item in items)
        {
            target.Add((TKey)item.Key!, item.Value);
        }
    }
}
