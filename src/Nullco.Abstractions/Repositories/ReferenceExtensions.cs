using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary>
/// <see cref="AggregateReference{T, TId}"/> の参照先をまとめて読む。 1 件ずつ <c>FindById</c> を呼ぶ N+1 を避けるために使う。
/// </summary>
/// <example>
/// <code>
/// var customers = await customerRepository.FindReferencedAsync(orders, o => o.Customer);
/// foreach (var order in orders) Print(order, customers[order.Customer]);
/// </code>
/// </example>
public static class ReferenceExtensions
{
    /// <summary><paramref name="sources"/> が参照する集約を、 参照を key にした辞書で返す。 参照先が存在しなければ、 辞書に含めない。</summary>
    public static IReadOnlyDictionary<AggregateReference<T, TId>, T> FindReferenced<TSource, T, TId>(
        this ICrudRepository<T, TId> repository,
        IEnumerable<TSource> sources,
        Func<TSource, AggregateReference<T, TId>> reference)
        where T : class
        => ByReference(Check(repository).FindMapById(Ids(sources, reference)));

    /// <summary><c>null</c> の参照は読み飛ばす。</summary>
    /// <inheritdoc cref="FindReferenced{TSource, T, TId}(ICrudRepository{T, TId}, IEnumerable{TSource}, Func{TSource, AggregateReference{T, TId}})"/>
    public static IReadOnlyDictionary<AggregateReference<T, TId>, T> FindReferenced<TSource, T, TId>(
        this ICrudRepository<T, TId> repository,
        IEnumerable<TSource> sources,
        Func<TSource, AggregateReference<T, TId>?> reference)
        where T : class
        => ByReference(Check(repository).FindMapById(Ids(sources, reference)));

    /// <inheritdoc cref="FindReferenced{TSource, T, TId}(ICrudRepository{T, TId}, IEnumerable{TSource}, Func{TSource, AggregateReference{T, TId}})"/>
    public static async Task<IReadOnlyDictionary<AggregateReference<T, TId>, T>> FindReferencedAsync<TSource, T, TId>(
        this IAsyncCrudRepository<T, TId> repository,
        IEnumerable<TSource> sources,
        Func<TSource, AggregateReference<T, TId>> reference,
        CancellationToken cancellationToken = default)
        where T : class
        => ByReference(await Check(repository).FindMapByIdAsync(Ids(sources, reference), cancellationToken).ConfigureAwait(false));

    /// <inheritdoc cref="FindReferenced{TSource, T, TId}(ICrudRepository{T, TId}, IEnumerable{TSource}, Func{TSource, AggregateReference{T, TId}?})"/>
    public static async Task<IReadOnlyDictionary<AggregateReference<T, TId>, T>> FindReferencedAsync<TSource, T, TId>(
        this IAsyncCrudRepository<T, TId> repository,
        IEnumerable<TSource> sources,
        Func<TSource, AggregateReference<T, TId>?> reference,
        CancellationToken cancellationToken = default)
        where T : class
        => ByReference(await Check(repository).FindMapByIdAsync(Ids(sources, reference), cancellationToken).ConfigureAwait(false));

    private static TRepository Check<TRepository>(TRepository repository)
        where TRepository : class
        => repository ?? throw new ArgumentNullException(nameof(repository));

    private static List<TId> Ids<TSource, T, TId>(IEnumerable<TSource> sources, Func<TSource, AggregateReference<T, TId>> reference)
        where T : class
    {
        if (reference is null) throw new ArgumentNullException(nameof(reference));
        return Ids(sources, s => (AggregateReference<T, TId>?)reference(s));
    }

    private static List<TId> Ids<TSource, T, TId>(IEnumerable<TSource> sources, Func<TSource, AggregateReference<T, TId>?> reference)
        where T : class
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        if (reference is null) throw new ArgumentNullException(nameof(reference));
        return sources.Select(reference).Where(static r => r is { Id: not null }).Select(static r => r!.Value.Id).Distinct().ToList();
    }

    private static IReadOnlyDictionary<AggregateReference<T, TId>, T> ByReference<T, TId>(IReadOnlyDictionary<TId, T> byId)
        where T : class
        => byId.ToDictionary(static p => new AggregateReference<T, TId>(p.Key), static p => p.Value);
}
