using System.Collections.Generic;

namespace Nullco.Abstractions;

/// <summary>
/// 集約 (aggregate) 単位の CRUD。 Spring Data の <c>CrudRepository</c> に相当する。
/// <c>partial class</c> でこの interface を宣言すると、 Generator が全メンバーを実装する。
/// </summary>
/// <typeparam name="T">集約ルートの型。</typeparam>
/// <typeparam name="TId">集約ルートの ID の型。 複合キーの場合は埋め込み ID の型。</typeparam>
public interface ICrudRepository<T, TId>
    where T : class
{
    /// <summary>新規なら INSERT、 既存なら UPDATE する。 採番後の ID を反映した instance を返すため、 以降は戻り値を使うこと。</summary>
    T Save(T entity);

    IReadOnlyList<T> SaveAll(IEnumerable<T> entities);

    T? FindById(TId id);

    bool ExistsById(TId id);

    IReadOnlyList<T> FindAll();

    IReadOnlyList<T> FindAllById(IEnumerable<TId> ids);

    /// <summary>存在する集約を、 ID を key にした辞書で返す。 参照先をまとめて読むときは <see cref="ReferenceExtensions"/> の <c>FindReferenced</c> を使う。</summary>
    IReadOnlyDictionary<TId, T> FindMapById(IEnumerable<TId> ids);

    long Count();

    void DeleteById(TId id);

    void Delete(T entity);

    void DeleteAllById(IEnumerable<TId> ids);

    void DeleteAll(IEnumerable<T> entities);

    void DeleteAll();
}

/// <summary>ページングとソートを加えた repository。 Spring Data の <c>PagingAndSortingRepository</c> に相当する。</summary>
public interface IPagingAndSortingRepository<T, TId> : ICrudRepository<T, TId>
    where T : class
{
    IReadOnlyList<T> FindAll(Sort sort);

    Page<T> FindAll(PageRequest page);
}

/// <summary>Query by Example。 Spring Data の <c>QueryByExampleExecutor</c> に相当する。</summary>
public interface IQueryByExampleRepository<T>
    where T : class
{
    T? FindOne(Example<T> example);

    IReadOnlyList<T> FindAll(Example<T> example);

    IReadOnlyList<T> FindAll(Example<T> example, Sort sort);

    Page<T> FindAll(Example<T> example, PageRequest page);

    long Count(Example<T> example);

    bool Exists(Example<T> example);
}
