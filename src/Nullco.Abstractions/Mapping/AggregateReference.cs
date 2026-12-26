namespace Nullco.Abstractions;

/// <summary>別の集約を ID だけで参照する (n-1 / n-m 用)。 DB には ID 列 1 つとして保存される。</summary>
public readonly record struct AggregateReference<T, TId>(TId Id) : IAggregateReference
    where T : class
{
    object? IAggregateReference.Id => Id;

    public static implicit operator AggregateReference<T, TId>(TId id) => new(id);
}

public static class AggregateReference
{
    public static AggregateReference<T, TId> To<T, TId>(TId id)
        where T : class
        => new(id);
}

internal interface IAggregateReference
{
    object? Id { get; }
}
