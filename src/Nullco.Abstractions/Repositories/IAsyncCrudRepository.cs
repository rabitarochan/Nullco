using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary><see cref="ICrudRepository{T, TId}"/> の非同期版。</summary>
public interface IAsyncCrudRepository<T, TId>
    where T : class
{
    /// <summary>新規なら INSERT、 既存なら UPDATE する。 採番後の ID を反映した instance を返すため、 以降は戻り値を使うこと。</summary>
    Task<T> SaveAsync(T entity, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<T>> SaveAllAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default);

    Task<T?> FindByIdAsync(TId id, CancellationToken cancellationToken = default);

    Task<bool> ExistsByIdAsync(TId id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<T>> FindAllAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<T>> FindAllByIdAsync(IEnumerable<TId> ids, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="ICrudRepository{T, TId}.FindMapById"/>
    Task<IReadOnlyDictionary<TId, T>> FindMapByIdAsync(IEnumerable<TId> ids, CancellationToken cancellationToken = default);

    Task<long> CountAsync(CancellationToken cancellationToken = default);

    Task DeleteByIdAsync(TId id, CancellationToken cancellationToken = default);

    Task DeleteAsync(T entity, CancellationToken cancellationToken = default);

    Task DeleteAllByIdAsync(IEnumerable<TId> ids, CancellationToken cancellationToken = default);

    Task DeleteAllAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default);

    Task DeleteAllAsync(CancellationToken cancellationToken = default);
}

/// <summary><see cref="IPagingAndSortingRepository{T, TId}"/> の非同期版。</summary>
public interface IAsyncPagingAndSortingRepository<T, TId> : IAsyncCrudRepository<T, TId>
    where T : class
{
    Task<IReadOnlyList<T>> FindAllAsync(Sort sort, CancellationToken cancellationToken = default);

    Task<Page<T>> FindAllAsync(PageRequest page, CancellationToken cancellationToken = default);
}

/// <summary><see cref="IQueryByExampleRepository{T}"/> の非同期版。</summary>
public interface IAsyncQueryByExampleRepository<T>
    where T : class
{
    Task<T?> FindOneAsync(Example<T> example, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<T>> FindAllAsync(Example<T> example, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<T>> FindAllAsync(Example<T> example, Sort sort, CancellationToken cancellationToken = default);

    Task<Page<T>> FindAllAsync(Example<T> example, PageRequest page, CancellationToken cancellationToken = default);

    Task<long> CountAsync(Example<T> example, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(Example<T> example, CancellationToken cancellationToken = default);
}
