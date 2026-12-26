using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary>
/// 集約の保存・読込・削除。 Spring Data JDBC の <c>JdbcAggregateTemplate</c> に相当し、
/// repository の生成コードは全てここに委譲する。 repository 内では <c>Aggregates</c> として参照でき、 独自の query を書くのに使える。
/// </summary>
/// <remarks>
/// 書き込みは必ず transaction 内で実行する。 進行中の <see cref="NullcoTransaction"/> があれば参加し、 無ければ操作ごとに開始する。
/// </remarks>
public sealed class AggregateOperations<T, TId> : QueryOperations<T>
    where T : class
{
    private string? _columnNames;
    private readonly AggregateMapping<T, TId> _mapping;
    private readonly EntityMapping<T> _root;
    private readonly RootPlan<T> _plan;

    public AggregateOperations(AggregateMapping<T, TId> mapping, OperationSettings settings)
        : base(settings, mapping.Dialect)
    {
        _mapping = mapping;
        _root = mapping.Root;
        _plan = mapping.RootPlan;
    }

    /// <summary>生成コード用。 ルートのテーブルの列名を改行区切りで返す。</summary>
    public string ColumnNames => _columnNames ??= string.Join("\n", _root.Columns.Select(static c => c.Name));

    /// <summary>集約の列の一部を DTO に読む query。</summary>
    public ProjectionOperations<T, TDto> Project<TDto>(ProjectionMapping<TDto> projection)
        => new(Settings, Dialect, _root, _plan.Sql, projection);

    // ---------- 保存 ----------

    public T Save(T entity) => Sync(WriteAsync(nameof(Save), entity, IsNew, false, default));

    public Task<T> SaveAsync(T entity, CancellationToken cancellationToken = default)
        => WriteAsync(nameof(Save), entity, IsNew, true, cancellationToken).AsTask();

    public IReadOnlyList<T> SaveAll(IEnumerable<T> entities) => Sync(WriteAllAsync(nameof(SaveAll), entities, IsNew, false, default));

    public Task<IReadOnlyList<T>> SaveAllAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
        => WriteAllAsync(nameof(SaveAll), entities, IsNew, true, cancellationToken).AsTask();

    /// <summary>新規かどうかを判定せずに INSERT する。 ID をアプリ側で採番した集約に使う。</summary>
    public T Insert(T entity) => Sync(WriteAsync(nameof(Insert), entity, static _ => true, false, default));

    public Task<T> InsertAsync(T entity, CancellationToken cancellationToken = default)
        => WriteAsync(nameof(Insert), entity, static _ => true, true, cancellationToken).AsTask();

    public IReadOnlyList<T> InsertAll(IEnumerable<T> entities) => Sync(WriteAllAsync(nameof(InsertAll), entities, static _ => true, false, default));

    public Task<IReadOnlyList<T>> InsertAllAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
        => WriteAllAsync(nameof(InsertAll), entities, static _ => true, true, cancellationToken).AsTask();

    /// <summary>新規かどうかを判定せずに UPDATE する。 行が無ければ <see cref="EntityNotFoundException"/>。</summary>
    public T Update(T entity) => Sync(WriteAsync(nameof(Update), entity, static _ => false, false, default));

    public Task<T> UpdateAsync(T entity, CancellationToken cancellationToken = default)
        => WriteAsync(nameof(Update), entity, static _ => false, true, cancellationToken).AsTask();

    public IReadOnlyList<T> UpdateAll(IEnumerable<T> entities) => Sync(WriteAllAsync(nameof(UpdateAll), entities, static _ => false, false, default));

    public Task<IReadOnlyList<T>> UpdateAllAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
        => WriteAllAsync(nameof(UpdateAll), entities, static _ => false, true, cancellationToken).AsTask();

    // ---------- 読込 ----------

    public T? FindById(TId id) => FindById(id, LockMode.None);

    /// <summary>行ロックを取得して読む。 ロックは進行中の transaction の終了まで続く。</summary>
    public T? FindById(TId id, LockMode lockMode) => Sync(FindByIdCore(id, lockMode, false, default));

    public Task<T?> FindByIdAsync(TId id, CancellationToken cancellationToken = default)
        => FindByIdAsync(id, LockMode.None, cancellationToken);

    public Task<T?> FindByIdAsync(TId id, LockMode lockMode, CancellationToken cancellationToken = default)
        => FindByIdCore(id, lockMode, true, cancellationToken).AsTask();

    public bool ExistsById(TId id) => Sync(ExistsByIdCore(id, false, default));

    public Task<bool> ExistsByIdAsync(TId id, CancellationToken cancellationToken = default)
        => ExistsByIdCore(id, true, cancellationToken).AsTask();

    public IReadOnlyList<T> FindAll() => Sync(FindListCore(AggregateQuery.All, false, default));

    public async Task<IReadOnlyList<T>> FindAllAsync(CancellationToken cancellationToken = default)
        => await FindListCore(AggregateQuery.All, true, cancellationToken, nameof(FindAll)).ConfigureAwait(false);

    public IReadOnlyList<T> FindAll(Sort sort) => Sync(FindListCore(AggregateQuery.All.OrderBy(sort), false, default));

    public async Task<IReadOnlyList<T>> FindAllAsync(Sort sort, CancellationToken cancellationToken = default)
        => await FindListCore(AggregateQuery.All.OrderBy(sort), true, cancellationToken, nameof(FindAll)).ConfigureAwait(false);

    public Page<T> FindAll(PageRequest page) => FindPage(AggregateQuery.All, page);

    public Task<Page<T>> FindAllAsync(PageRequest page, CancellationToken cancellationToken = default)
        => FindPageAsync(AggregateQuery.All, page, cancellationToken);

    /// <summary>存在する集約だけを返す。 順序は保証しない。</summary>
    public IReadOnlyList<T> FindAllById(IEnumerable<TId> ids) => Sync(FindAllByIdCore(ids, false, default));

    public Task<IReadOnlyList<T>> FindAllByIdAsync(IEnumerable<TId> ids, CancellationToken cancellationToken = default)
        => FindAllByIdCore(ids, true, cancellationToken).AsTask();

    /// <summary>存在する集約を、 ID を key にした辞書で返す。</summary>
    public IReadOnlyDictionary<TId, T> FindMapById(IEnumerable<TId> ids) => Sync(FindMapByIdCore(ids, false, default));

    public Task<IReadOnlyDictionary<TId, T>> FindMapByIdAsync(IEnumerable<TId> ids, CancellationToken cancellationToken = default)
        => FindMapByIdCore(ids, true, cancellationToken).AsTask();

    public long Count() => Count(AggregateQuery.All);

    public Task<long> CountAsync(CancellationToken cancellationToken = default) => CountAsync(AggregateQuery.All, cancellationToken);

    public long Count(AggregateQuery query) => Sync(CountCore(query, false, default));

    public Task<long> CountAsync(AggregateQuery query, CancellationToken cancellationToken = default)
        => CountCore(query, true, cancellationToken).AsTask();

    public bool Exists(AggregateQuery query) => Sync(ExistsCore(query, false, default));

    public Task<bool> ExistsAsync(AggregateQuery query, CancellationToken cancellationToken = default)
        => ExistsCore(query, true, cancellationToken).AsTask();

    // ---------- Query by Example ----------

    public T? FindOne(Example<T> example) => FindOne(ToQuery(example));

    public Task<T?> FindOneAsync(Example<T> example, CancellationToken cancellationToken = default)
        => FindOneAsync(ToQuery(example), cancellationToken);

    public IReadOnlyList<T> FindAll(Example<T> example) => FindList(ToQuery(example));

    public async Task<IReadOnlyList<T>> FindAllAsync(Example<T> example, CancellationToken cancellationToken = default)
        => await FindListAsync(ToQuery(example), cancellationToken).ConfigureAwait(false);

    public IReadOnlyList<T> FindAll(Example<T> example, Sort sort) => FindList(ToQuery(example).OrderBy(sort));

    public async Task<IReadOnlyList<T>> FindAllAsync(Example<T> example, Sort sort, CancellationToken cancellationToken = default)
        => await FindListAsync(ToQuery(example).OrderBy(sort), cancellationToken).ConfigureAwait(false);

    public Page<T> FindAll(Example<T> example, PageRequest page) => FindPage(ToQuery(example), page);

    public Task<Page<T>> FindAllAsync(Example<T> example, PageRequest page, CancellationToken cancellationToken = default)
        => FindPageAsync(ToQuery(example), page, cancellationToken);

    public long Count(Example<T> example) => Count(ToQuery(example));

    public Task<long> CountAsync(Example<T> example, CancellationToken cancellationToken = default)
        => CountAsync(ToQuery(example), cancellationToken);

    public bool Exists(Example<T> example) => Exists(ToQuery(example));

    public Task<bool> ExistsAsync(Example<T> example, CancellationToken cancellationToken = default)
        => ExistsAsync(ToQuery(example), cancellationToken);

    // ---------- 削除 ----------

    /// <summary>ID で削除する。 該当行が無くても例外にしない。</summary>
    public void DeleteById(TId id) => DeleteAllById(new[] { id });

    public Task DeleteByIdAsync(TId id, CancellationToken cancellationToken = default)
        => DeleteAllByIdAsync(new[] { id }, cancellationToken);

    public void DeleteAllById(IEnumerable<TId> ids) => Sync(DeleteAllByIdCore(ids, false, default));

    public Task DeleteAllByIdAsync(IEnumerable<TId> ids, CancellationToken cancellationToken = default)
        => DeleteAllByIdCore(ids, true, cancellationToken).AsTask();

    /// <summary>集約を削除する。 version 列があれば照合し、 不一致なら <see cref="OptimisticLockingException"/>。</summary>
    public void Delete(T entity) => DeleteAll(new[] { entity });

    public Task DeleteAsync(T entity, CancellationToken cancellationToken = default)
        => DeleteAllAsync(new[] { entity }, cancellationToken);

    public void DeleteAll(IEnumerable<T> entities) => Sync(DeleteEntitiesCore(entities, false, default));

    public Task DeleteAllAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
        => DeleteEntitiesCore(entities, true, cancellationToken).AsTask();

    /// <summary>全集約を削除する。 event と callback は発生しない。</summary>
    public void DeleteAll() => Sync(DeleteEverythingCore(false, default));

    public Task DeleteAllAsync(CancellationToken cancellationToken = default)
        => DeleteEverythingCore(true, cancellationToken).AsTask();

    /// <summary>条件に合う集約を子ごと削除し、 件数を返す。 event と callback は発生しない。</summary>
    public long Delete(AggregateQuery query) => Sync(DeleteByQueryCore(query, false, default));

    public Task<long> DeleteAsync(AggregateQuery query, CancellationToken cancellationToken = default)
        => DeleteByQueryCore(query, true, cancellationToken).AsTask();

    // ---------- 手書き SQL の結果 ----------

    /// <summary>生成コード用。 手書き SQL の結果を集約として読み、 子も読み込む。 <paramref name="reader"/> は閉じられる。</summary>
    public List<T> Materialize(DbConnection connection, DbDataReader reader)
        => Sync(MaterializeCore(new DbSession(connection, false, Dialect, QueryActivity(), default, statementCount: 1), reader));

    public Task<List<T>> MaterializeAsync(DbConnection connection, DbDataReader reader, CancellationToken cancellationToken = default)
        => MaterializeCore(new DbSession(connection, true, Dialect, QueryActivity(), cancellationToken, statementCount: 1), reader).AsTask();

    /// <summary>手書き SQL を実行中の query method の activity。 子を読む SQL も同じ activity に記録する。</summary>
    private Activity? QueryActivity()
        => Settings.EmitObservability && Settings.EmitSqlInActivity && Activity.Current is { } current && ReferenceEquals(current.Source, NullcoActivity.Source)
            ? current
            : null;

    // ---------- 実装 ----------

    private protected override Func<DbDataReader, Func<DbDataReader, T>>? RowReader
        => _plan.Children.Length > 0
            ? null
            : reader =>
            {
                var ordinals = _root.ResolveOrdinals(reader);
                return r => AfterConvert(_root.Materialize(r, ordinals));
            };

    private protected override SqlText BuildQuery(DbSession session, AggregateQuery query)
    {
        // 主キーを含む行に重複は無いため、 DISTINCT は付けない。 付けると ORDER BY の式を拒否する DB がある
        return BuildSelect(session, _plan.Sql.Select, query);
    }

    private SqlText BuildSelect(DbSession session, string select, AggregateQuery query)
    {
        var sql = session.Sql();
        if (query.Statement is null)
        {
            QueryRenderer.AppendSelect(sql, _root, _plan.Sql, select, query);
        }
        else
        {
            QueryRenderer.AppendStatement(sql, _root, query);
        }
        return sql;
    }

    private protected override ValueTask<List<T>> LoadAsync(DbSession session, AggregateQuery query)
        => LoadAsync(session, BuildQuery(session, query));

    private async ValueTask<List<T>> LoadAsync(DbSession session, SqlText sql)
    {
        using var command = session.CreateCommand(sql);
        var reader = session.IsAsync
            ? await command.ExecuteReaderAsync(session.CancellationToken).ConfigureAwait(false)
            : command.ExecuteReader();
        return await MaterializeCore(session, reader).ConfigureAwait(false);
    }

    private protected override ValueTask<long> CountAsync(DbSession session, AggregateQuery query)
    {
        var sql = session.Sql();
        QueryRenderer.AppendCount(sql, _root, _plan.Sql, query);
        return session.CountAsync(sql);
    }

    private async ValueTask<List<T>> MaterializeCore(DbSession session, DbDataReader reader)
    {
        var items = new List<T>();
        int[] ordinals;
        try
        {
            ordinals = _root.ResolveOrdinals(reader);
        }
        catch
        {
            await session.CloseAsync(reader).ConfigureAwait(false);
            throw;
        }
        await session.ReadToEndAsync(reader, r => items.Add(_root.Materialize(r, ordinals))).ConfigureAwait(false);
        if (_plan.Children.Length > 0 && items.Count > 0)
        {
            var identities = items.ConvertAll(_root.GetId);
            foreach (var child in _plan.Children)
            {
                await child.LoadAsync(session, items, identities).ConfigureAwait(false);
            }
        }
        for (var i = 0; i < items.Count; i++)
        {
            items[i] = AfterConvert(items[i]);
        }
        return items;
    }

    private ValueTask<T> WriteAsync(string operation, T entity, Func<T, bool> isNew, bool isAsync, CancellationToken ct)
    {
        if (entity is null) throw new ArgumentNullException(nameof(entity));
        return RunAsync(operation, isAsync, transactional: true, ct, async s => (await WriteCoreAsync(s, new[] { entity }, isNew).ConfigureAwait(false))[0]);
    }

    private ValueTask<IReadOnlyList<T>> WriteAllAsync(string operation, IEnumerable<T> entities, Func<T, bool> isNew, bool isAsync, CancellationToken ct)
    {
        if (entities is null) throw new ArgumentNullException(nameof(entities));
        return RunAsync<IReadOnlyList<T>>(operation, isAsync, transactional: true, ct, async s => await WriteCoreAsync(s, entities, isNew).ConfigureAwait(false));
    }

    /// <summary>
    /// 集約をまとめて保存する。 ルートの行を渡された順に書いてから、 全集約の子をテーブルごとにまとめて書く。
    /// </summary>
    private async ValueTask<List<T>> WriteCoreAsync(DbSession session, IEnumerable<T> entities, Func<T, bool> isNew)
    {
        var saved = new List<T>();
        var batch = new WriteBatch();
        foreach (var entity in entities)
        {
            if (entity is null) throw new ArgumentNullException(nameof(entities), "The sequence contains a null aggregate.");
            if (!batch.TryReserve(entity, _root))
            {
                // 同じ集約の 2 回目の保存は、 1 回目の結果 (採番された ID、 version、 子の行) を見てから行う
                await FlushAsync(session, batch, saved).ConfigureAwait(false);
                batch = new WriteBatch();
                batch.TryReserve(entity, _root);
            }
            if (isNew(entity))
            {
                batch.Add(PrepareInsert(session, entity), isNew: true);
            }
            else
            {
                await InsertPendingRootsAsync(session, batch).ConfigureAwait(false);
                batch.Add(await UpdateRootAsync(session, entity).ConfigureAwait(false), isNew: false);
                batch.WrittenRoots = batch.Entities.Count;
            }
        }
        await FlushAsync(session, batch, saved).ConfigureAwait(false);
        return saved;
    }

    /// <summary>書き込みを待っている、 新規の集約ルートを INSERT する。</summary>
    private async ValueTask InsertPendingRootsAsync(DbSession session, WriteBatch batch)
    {
        var start = batch.WrittenRoots;
        var roots = batch.Entities.GetRange(start, batch.Entities.Count - start);
        await _plan.Rows.InsertAsync(session, roots).ConfigureAwait(false);
        for (var i = 0; i < roots.Count; i++)
        {
            batch.Entities[start + i] = roots[i];
        }
        batch.WrittenRoots = batch.Entities.Count;
    }

    private async ValueTask FlushAsync(DbSession session, WriteBatch batch, List<T> saved)
    {
        await InsertPendingRootsAsync(session, batch).ConfigureAwait(false);
        var entities = batch.Entities;
        if (_plan.Children.Length > 0 && entities.Count > 0)
        {
            var ids = entities.ConvertAll(_root.GetId);
            var updated = ids.Where((_, i) => !batch.IsNew[i]).ToList();
            // Spring Data JDBC と同じく、 子は差分を取らずに入れ直す
            foreach (var child in _plan.Children)
            {
                await child.DeleteAsync(session, _plan.Rows.IdCodecs, updated).ConfigureAwait(false);
            }
            foreach (var child in _plan.Children)
            {
                await child.InsertAsync(session, entities, ids).ConfigureAwait(false);
            }
        }
        for (var i = 0; i < entities.Count; i++)
        {
            saved.Add(AfterSave(session, entities[i], batch.IsNew[i]));
        }
    }

    /// <summary>Spring と同じ順で判定する: <see cref="IPersistable"/>、 version、 ID。</summary>
    private bool IsNew(T entity)
    {
        if (entity is IPersistable persistable)
        {
            return persistable.IsNew;
        }
        if (_root.VersionColumn is { } version)
        {
            var value = version.Get(entity);
            return value is null || (!version.IsNullable && EntityMapping<T>.IsUnset(value));
        }
        return _root.IsIdUnset(entity);
    }

    private T PrepareInsert(DbSession session, T entity)
    {
        entity = Audit(entity, isNew: true);
        entity = BeforeConvert(entity);
        if (_root.VersionColumn is { } version)
        {
            // null 許容なら 0、 そうでなければ 0 が「新規」を表すため 1 から始める
            entity = session.Assign(version, entity, version.IsNullable ? 0 : 1);
        }
        return BeforeSave(entity, isNew: true);
    }

    private async ValueTask<T> UpdateRootAsync(DbSession session, T entity)
    {
        entity = Audit(entity, isNew: false);
        entity = BeforeConvert(entity);
        entity = BeforeSave(entity, isNew: false);
        var id = _root.GetId(entity);
        if (_plan.Sql.Update is not { } update)
        {
            // 更新する列が無い集約。 UPDATE の件数で確かめられないので、 存在だけを確認する
            var exists = session.Sql(_plan.Sql.ExistsById);
            BindId(exists, id);
            if (await session.ScalarAsync(exists).ConfigureAwait(false) is null)
            {
                throw new EntityNotFoundException($"{Describe(id)} does not exist, so it could not be updated.");
            }
            return entity;
        }

        var version = _root.VersionColumn;
        var currentVersion = version?.Get(entity);
        var nextVersion = version?.Codec.Coerce(Convert.ToInt64(currentVersion ?? -1L, System.Globalization.CultureInfo.InvariantCulture) + 1);
        var sql = session.Sql(version is not null && currentVersion is null ? _plan.Sql.UpdateUnversioned! : update);
        foreach (var column in _root.Columns)
        {
            if (!column.Is(ColumnRole.Id | ColumnRole.Version | ColumnRole.ReadOnly | ColumnRole.InsertOnly))
            {
                sql.Bind(column.Parameter, column.Codec, column.Get(entity));
            }
        }
        if (version is not null)
        {
            sql.Bind(version.Parameter, version.Codec, nextVersion);
        }
        BindId(sql, id);
        BindCurrentVersion(sql, currentVersion);
        var affected = await session.ExecuteAsync(sql).ConfigureAwait(false);
        if (affected == 0)
        {
            throw version is null
                ? new EntityNotFoundException($"{Describe(id)} does not exist, so it could not be updated.")
                : new OptimisticLockingException($"{Describe(id)} was updated or deleted since version {currentVersion ?? "null"} was read.");
        }
        return version is null ? entity : session.Assign(version, entity, nextVersion);
    }

    private void BindId(SqlText sql, object?[] id)
    {
        for (var i = 0; i < id.Length; i++)
        {
            sql.Bind(_root.IdColumns[i].Parameter, _root.IdColumns[i].Codec, id[i]);
        }
    }

    private void BindCurrentVersion(SqlText sql, object? version)
    {
        if (version is not null)
        {
            sql.Bind(_plan.Sql.CurrentVersionParameter!, _root.VersionColumn!.Codec, version);
        }
    }

    private ValueTask<T?> FindByIdCore(TId id, LockMode lockMode, bool isAsync, CancellationToken ct)
    {
        var split = _mapping.SplitId(id);
        return RunAsync<T?>(nameof(FindById), isAsync, transactional: false, ct, async s =>
        {
            SqlText sql;
            if (lockMode == LockMode.None)
            {
                sql = s.Sql(_plan.Sql.SelectById);
                BindId(sql, split);
            }
            else
            {
                sql = BuildQuery(s, new AggregateQuery { Criteria = IdEquals(split), Lock = lockMode });
            }
            var items = await LoadAsync(s, sql).ConfigureAwait(false);
            return items.Count == 0 ? null : items[0];
        });
    }

    private ValueTask<IReadOnlyList<T>> FindAllByIdCore(IEnumerable<TId> ids, bool isAsync, CancellationToken ct)
    {
        if (ids is null) throw new ArgumentNullException(nameof(ids));
        var distinct = ids.Select(_mapping.SplitId).Distinct(IdentityComparer.Instance).ToList();
        return RunAsync<IReadOnlyList<T>>(nameof(FindAllById), isAsync, transactional: false, ct, async s => await LoadByIdsAsync(s, distinct).ConfigureAwait(false));
    }

    private ValueTask<IReadOnlyDictionary<TId, T>> FindMapByIdCore(IEnumerable<TId> ids, bool isAsync, CancellationToken ct)
    {
        if (ids is null) throw new ArgumentNullException(nameof(ids));
        // 複合キーは列の値から ID の型を組み立て直せないため、 渡された ID を key に使う
        var byIdentity = new Dictionary<object?[], TId>(IdentityComparer.Instance);
        foreach (var id in ids)
        {
            byIdentity[_mapping.SplitId(id)] = id;
        }
        return RunAsync<IReadOnlyDictionary<TId, T>>(nameof(FindMapById), isAsync, transactional: false, ct, async s =>
        {
            var result = new Dictionary<TId, T>(byIdentity.Count);
            foreach (var item in await LoadByIdsAsync(s, byIdentity.Keys.ToList()).ConfigureAwait(false))
            {
                // 文字列の ID を大文字小文字の区別なく照合する DB では、 渡した値と違う表記の行が返ることがある
                if (byIdentity.TryGetValue(_root.GetId(item), out var id))
                {
                    result[id] = item;
                }
            }
            return result;
        });
    }

    private async ValueTask<List<T>> LoadByIdsAsync(DbSession session, List<object?[]> ids)
    {
        var idParameters = Array.ConvertAll(_root.IdColumns, static c => c.Parameter);
        var result = new List<T>(ids.Count);
        for (var start = 0; start < ids.Count; start += KeyList.BatchSize)
        {
            var batch = ids.GetRange(start, Math.Min(KeyList.BatchSize, ids.Count - start));
            var sql = KeyList.Render(session, _plan.Sql.SelectByIds, _plan.Sql.IdCondition, idParameters, _plan.Rows.IdCodecs, idParameters.Length, batch);
            result.AddRange(await LoadAsync(session, sql).ConfigureAwait(false));
        }
        return result;
    }

    private ValueTask<long> CountCore(AggregateQuery query, bool isAsync, CancellationToken ct)
        => RunAsync(nameof(Count), isAsync, transactional: false, ct, s => CountAsync(s, query));

    private ValueTask<bool> ExistsByIdCore(TId id, bool isAsync, CancellationToken ct)
    {
        var split = _mapping.SplitId(id);
        return RunAsync(nameof(ExistsById), isAsync, transactional: false, ct, async s =>
        {
            var sql = s.Sql(_plan.Sql.ExistsById);
            BindId(sql, split);
            return await s.ScalarAsync(sql).ConfigureAwait(false) is not null;
        });
    }

    private ValueTask<bool> ExistsCore(AggregateQuery query, bool isAsync, CancellationToken ct)
        => RunAsync(nameof(Exists), isAsync, transactional: false, ct, async s =>
        {
            var sql = BuildSelect(s, _plan.Sql.Exists, new AggregateQuery { Criteria = query.Criteria, Statement = query.Statement, Limit = 1 });
            return await s.ScalarAsync(sql).ConfigureAwait(false) is not null;
        });

    private ValueTask<bool> DeleteAllByIdCore(IEnumerable<TId> ids, bool isAsync, CancellationToken ct)
    {
        if (ids is null) throw new ArgumentNullException(nameof(ids));
        var split = ids.Select(_mapping.SplitId).ToList();
        return RunAsync(nameof(DeleteById), isAsync, transactional: true, ct, async s =>
        {
            if (Context.HasEventListeners) split.ForEach(id => Context.Publish(new BeforeDeleteEvent<T>(null, PublicId(id))));
            await DeleteRowsAsync(s, split).ConfigureAwait(false);
            if (Context.HasEventListeners) split.ForEach(id => Context.Publish(new AfterDeleteEvent<T>(null, PublicId(id))));
            return true;
        });
    }

    private ValueTask<bool> DeleteEntitiesCore(IEnumerable<T> entities, bool isAsync, CancellationToken ct)
    {
        if (entities is null) throw new ArgumentNullException(nameof(entities));
        return RunAsync(nameof(Delete), isAsync, transactional: true, ct, async s =>
        {
            var deleted = new List<T>();
            var ids = new List<object?[]>();
            foreach (var original in entities)
            {
                var entity = original ?? throw new ArgumentNullException(nameof(entities), "The sequence contains a null aggregate.");
                foreach (var callback in Context.Callbacks)
                {
                    if (callback is IBeforeDeleteCallback<T> before) entity = before.OnBeforeDelete(entity);
                }
                var id = _root.GetId(entity);
                if (Context.HasEventListeners) Context.Publish(new BeforeDeleteEvent<T>(entity, PublicId(id)));
                deleted.Add(entity);
                ids.Add(id);
            }

            if (_root.VersionColumn is { } version)
            {
                await DeleteChildrenAsync(s, ids).ConfigureAwait(false);
                for (var i = 0; i < ids.Count; i++)
                {
                    await DeleteVersionAsync(s, ids[i], version.Get(deleted[i])).ConfigureAwait(false);
                }
            }
            else
            {
                await DeleteRowsAsync(s, ids).ConfigureAwait(false);
            }

            for (var i = 0; i < ids.Count; i++)
            {
                var entity = deleted[i];
                foreach (var callback in Context.Callbacks)
                {
                    if (callback is IAfterDeleteCallback<T> after) entity = after.OnAfterDelete(entity);
                }
                if (Context.HasEventListeners) Context.Publish(new AfterDeleteEvent<T>(entity, PublicId(ids[i])));
                s.AfterCommit(() => Context.PublishDomainEvents(entity));
            }
            return true;
        });
    }

    private ValueTask<bool> DeleteEverythingCore(bool isAsync, CancellationToken ct)
        => RunAsync(nameof(DeleteAll), isAsync, transactional: true, ct, async s =>
        {
            foreach (var child in _plan.Children)
            {
                await child.DeleteAllAsync(s).ConfigureAwait(false);
            }
            await s.ExecuteAsync(s.Sql(_plan.Sql.DeleteAll)).ConfigureAwait(false);
            return true;
        });

    private ValueTask<long> DeleteByQueryCore(AggregateQuery query, bool isAsync, CancellationToken ct)
        => RunAsync(nameof(Delete), isAsync, transactional: true, ct, async s =>
        {
            if (query.Statement is { SelectsIds: false } statement)
            {
                var delete = s.Sql(statement.Sql);
                statement.BindTo(delete, _root);
                return await s.ExecuteAsync(delete).ConfigureAwait(false);
            }
            if (query.Statement is null && _plan.Children.Length == 0 && query.Limit is null && query.Offset == 0)
            {
                var sql = s.Sql(_plan.Sql.DeleteAll);
                QueryRenderer.AppendWhere(sql, _root, query.Criteria);
                return await s.ExecuteAsync(sql).ConfigureAwait(false);
            }
            var ids = new List<object?[]>();
            await s.QueryAsync(BuildSelect(s, _plan.Sql.SelectIds, query), reader =>
            {
                var id = new object?[_plan.Rows.IdCodecs.Length];
                for (var i = 0; i < id.Length; i++)
                {
                    id[i] = _plan.Rows.IdCodecs[i].Read(reader, i);
                }
                ids.Add(id);
            }).ConfigureAwait(false);
            return await DeleteRowsAsync(s, ids).ConfigureAwait(false);
        });

    /// <summary>集約を子ごと削除し、 削除したルートの行数を返す。</summary>
    private async ValueTask<long> DeleteRowsAsync(DbSession session, List<object?[]> ids)
    {
        await DeleteChildrenAsync(session, ids).ConfigureAwait(false);
        var parameters = Array.ConvertAll(_root.IdColumns, static c => c.Parameter);
        return await KeyList.DeleteAsync(session, _plan.Sql.Delete, _plan.Sql.DeleteByIds, _plan.Sql.IdCondition, parameters, _plan.Rows.IdCodecs, ids).ConfigureAwait(false);
    }

    private async ValueTask DeleteChildrenAsync(DbSession session, List<object?[]> ids)
    {
        foreach (var child in _plan.Children)
        {
            await child.DeleteAsync(session, _plan.Rows.IdCodecs, ids).ConfigureAwait(false);
        }
    }

    private async ValueTask DeleteVersionAsync(DbSession session, object?[] id, object? version)
    {
        var sql = session.Sql(version is null ? _plan.Sql.DeleteUnversioned! : _plan.Sql.DeleteVersion!);
        BindId(sql, id);
        BindCurrentVersion(sql, version);
        if (await session.ExecuteAsync(sql).ConfigureAwait(false) == 0)
        {
            throw new OptimisticLockingException($"{Describe(id)} was updated or deleted since version {version ?? "null"} was read.");
        }
    }

    private Criteria IdEquals(object?[] id)
    {
        var criteria = Criteria.Where(_root.IdColumns[0].Path).Is(id[0]);
        for (var i = 1; i < id.Length; i++)
        {
            criteria = criteria.And(_root.IdColumns[i].Path).Is(id[i]);
        }
        return criteria;
    }

    private AggregateQuery ToQuery(Example<T> example)
    {
        if (example is null) throw new ArgumentNullException(nameof(example));
        return new AggregateQuery { Criteria = QueryRenderer.FromExample(_root, example) };
    }

    private T Audit(T entity, bool isNew)
    {
        object? auditor = null;
        var auditorResolved = false;
        DateTimeOffset? now = null;
        foreach (var column in _root.Columns)
        {
            var isDate = column.Is(ColumnRole.LastModifiedDate) || (isNew && column.Is(ColumnRole.CreatedDate));
            var isUser = column.Is(ColumnRole.LastModifiedBy) || (isNew && column.Is(ColumnRole.CreatedBy));
            if (isDate)
            {
                // 作成日時と更新日時が 1 回の保存でずれないように、 時計は 1 度だけ読む
                now ??= Context.Clock();
                entity = column.With(entity, column.Codec.ClrType == typeof(DateTime) ? now.Value.UtcDateTime : now.Value);
            }
            else if (isUser)
            {
                if (!auditorResolved)
                {
                    auditor = Context.CurrentAuditor?.Invoke();
                    auditorResolved = true;
                }
                if (auditor is not null)
                {
                    entity = column.With(entity, auditor);
                }
            }
        }
        return entity;
    }

    private T BeforeConvert(T entity)
    {
        foreach (var callback in Context.Callbacks)
        {
            if (callback is IBeforeConvertCallback<T> typed) entity = typed.OnBeforeConvert(entity);
        }
        if (Context.HasEventListeners) Context.Publish(new BeforeConvertEvent<T>(entity, PublicId(_root.GetId(entity))));
        return entity;
    }

    private T BeforeSave(T entity, bool isNew)
    {
        foreach (var callback in Context.Callbacks)
        {
            if (callback is IBeforeSaveCallback<T> typed) entity = typed.OnBeforeSave(entity, isNew);
        }
        if (Context.HasEventListeners) Context.Publish(new BeforeSaveEvent<T>(entity, PublicId(_root.GetId(entity)), isNew));
        return entity;
    }

    private T AfterSave(DbSession session, T entity, bool isNew)
    {
        foreach (var callback in Context.Callbacks)
        {
            if (callback is IAfterSaveCallback<T> typed) entity = typed.OnAfterSave(entity);
        }
        if (Context.HasEventListeners) Context.Publish(new AfterSaveEvent<T>(entity, PublicId(_root.GetId(entity)), isNew));
        // 取り消された変更の event を流さないよう、 書き込みが確定してから発行する
        session.AfterCommit(() => Context.PublishDomainEvents(entity));
        return entity;
    }

    private T AfterConvert(T entity)
    {
        foreach (var callback in Context.Callbacks)
        {
            if (callback is IAfterConvertCallback<T> typed) entity = typed.OnAfterConvert(entity);
        }
        if (Context.HasEventListeners) Context.Publish(new AfterConvertEvent<T>(entity, PublicId(_root.GetId(entity))));
        return entity;
    }

    /// <summary>event に載せる ID。 複合キーは列値の配列のまま渡す。</summary>
    private static object? PublicId(object?[] id) => id.Length == 1 ? id[0] : id;

    private static string Describe(object?[] id) => $"{typeof(T).Name} with id ({string.Join(", ", id)})";

    /// <summary>まとめて保存する集約。</summary>
    private sealed class WriteBatch
    {
        private readonly HashSet<object?[]> _ids = new(IdentityComparer.Instance);
        private readonly HashSet<T> _instances = new(InstanceComparer.Instance);

        public List<T> Entities { get; } = new();

        public List<bool> IsNew { get; } = new();

        /// <summary><see cref="Entities"/> のうち、 ルートの行を書き終えた数。</summary>
        public int WrittenRoots { get; set; }

        /// <summary>同じ集約がまだ含まれていなければ <c>true</c>。 ID が無い新規の集約は、 同じ instance かどうかで判定する。</summary>
        public bool TryReserve(T entity, EntityMapping<T> root)
            => _instances.Add(entity) && (root.IsIdUnset(entity) || _ids.Add(root.GetId(entity)));

        public void Add(T entity, bool isNew)
        {
            Entities.Add(entity);
            IsNew.Add(isNew);
        }
    }

    private sealed class InstanceComparer : IEqualityComparer<T>
    {
        public static InstanceComparer Instance { get; } = new();

        public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

        public int GetHashCode(T obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
