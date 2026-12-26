using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary>1 テーブル分の行の読み書き。 ルートと子で共有する。</summary>
internal sealed class RowAccess<TEntity>(EntityMapping<TEntity> mapping, TableSql sql, RelationalDialect dialect)
    where TEntity : class
{
    public ColumnCodec[] IdCodecs { get; } = Array.ConvertAll(mapping.IdColumns, static c => c.Codec);

    /// <summary>1 行を INSERT し、 採番された ID を反映した entity を返す。</summary>
    /// <param name="session">実行に使う session。</param>
    /// <param name="entity">保存する entity。</param>
    /// <param name="bindLink">親への参照など、 entity に無い列の値を渡す。</param>
    public async ValueTask<TEntity> InsertAsync(DbSession session, TEntity entity, Action<SqlText>? bindLink = null)
    {
        ColumnMapping<TEntity>? generated = null;
        if (mapping.IdColumns.Length == 1 && mapping.IsIdUnset(entity))
        {
            var id = mapping.IdColumns[0];
            if (sql.NextId is { } nextId)
            {
                entity = session.Assign(id, entity, await session.ScalarAsync(session.Sql(nextId)).ConfigureAwait(false));
            }
            else
            {
                generated = id;
            }
        }

        var insert = session.Sql(generated is null ? sql.Insert : sql.InsertGeneratingId!);
        foreach (var column in mapping.Columns)
        {
            if (!column.Is(ColumnRole.ReadOnly) && !ReferenceEquals(column, generated))
            {
                insert.Bind(column.Parameter, column.Codec, column.Get(entity));
            }
        }
        bindLink?.Invoke(insert);

        if (generated is null)
        {
            await session.ExecuteAsync(insert).ConfigureAwait(false);
            return entity;
        }
        var key = await ReadGeneratedKeyAsync(session, insert, generated).ConfigureAwait(false);
        return session.Assign(generated, entity, key
            ?? throw new NullcoDataException($"The database did not return a generated key for '{mapping.Table}.{generated.Name}'."));
    }

    private async ValueTask<object?> ReadGeneratedKeyAsync(DbSession session, SqlText insert, ColumnMapping<TEntity> column)
    {
        switch (dialect.KeyStrategy)
        {
            case GeneratedKeyStrategy.LastInsertId:
                return await session.ScalarAsync(insert).ConfigureAwait(false);
            case GeneratedKeyStrategy.ReturningIntoParameter:
                return await session.ExecuteWithOutputAsync(insert, command => CreateKeyParameter(command, column.Codec.ClrType)).ConfigureAwait(false);
            default:
                object? key = null;
                await session.QueryAsync(insert, reader => key = column.Codec.Read(reader, 0)).ConfigureAwait(false);
                return key;
        }
    }

    private DbParameter CreateKeyParameter(DbCommand command, Type clrType)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = dialect.ParameterPrefix + RelationalDialect.GeneratedIdParameter;
        parameter.Direction = ParameterDirection.Output;
        if (IsIntegral(clrType))
        {
            parameter.DbType = DbType.Int64;
        }
        else if (clrType == typeof(Guid))
        {
            parameter.DbType = DbType.Binary;
            parameter.Size = 16;
        }
        else
        {
            parameter.DbType = DbType.String;
            parameter.Size = 4000;
        }
        return parameter;
    }

    private static bool IsIntegral(Type type)
        => type == typeof(long) || type == typeof(int) || type == typeof(short) || type == typeof(byte)
            || type == typeof(ulong) || type == typeof(uint) || type == typeof(ushort) || type == typeof(sbyte);
}

/// <summary>集約ルートのテーブル。</summary>
internal sealed class RootPlan<T>(EntityMapping<T> mapping, RootSql sql, RelationalDialect dialect)
    where T : class
{
    public RootSql Sql { get; } = sql;

    public RowAccess<T> Rows { get; } = new(mapping, sql, dialect);

    public ChildPlan<T>[] Children { get; } = ChildPlan<T>.CreateAll(mapping, Array.ConvertAll(mapping.IdColumns, static c => c.Codec), sql, dialect);
}

/// <summary>子テーブルの操作。 親の型だけが見える形で木を辿る。</summary>
internal abstract class ChildPlan<TParent>
    where TParent : class
{
    /// <summary><paramref name="identity"/> は、 子テーブルから親の行を参照する列の codec。</summary>
    public static ChildPlan<TParent>[] CreateAll(EntityMapping<TParent> parent, ColumnCodec[] identity, TableSql sql, RelationalDialect dialect)
    {
        var plans = new ChildPlan<TParent>[parent.Children.Length];
        for (var i = 0; i < plans.Length; i++)
        {
            plans[i] = parent.Children[i].CreatePlan(identity, sql.Children[i], dialect);
        }
        return plans;
    }

    /// <summary>子行を INSERT する。 子の ID が採番された場合は、 反映済みの親を返す。</summary>
    public abstract ValueTask<TParent> InsertAsync(DbSession session, TParent parent, object?[] parentIdentity);

    /// <summary>親の一覧に対する子を 1 query でまとめて読み、 <paramref name="parents"/> の要素を置き換える。</summary>
    public abstract ValueTask LoadAsync(DbSession session, List<TParent> parents, List<object?[]> parentIdentities);

    /// <summary>指定した集約ルートに属する行を、 末端から順に削除する。</summary>
    public abstract ValueTask DeleteAsync(DbSession session, ColumnCodec[] rootIdCodecs, object?[] rootId);

    /// <summary>全集約の子行を、 末端から順に削除する。</summary>
    public abstract ValueTask DeleteAllAsync(DbSession session);
}

internal sealed class ChildPlan<TParent, TChild> : ChildPlan<TParent>
    where TParent : class
    where TChild : class
{
    // SQL Server の上限 (2100 parameter) に、 複合キーでも収まる件数
    private const int LoadBatchSize = 400;

    private readonly ChildMapping<TParent, TChild> _relation;
    private readonly ChildSql _sql;
    private readonly RowAccess<TChild> _rows;
    private readonly int _backReferenceCount;
    // 親を参照する列と、 List の index や Map の key の列
    private readonly ColumnCodec[] _linkCodecs;
    private readonly ChildPlan<TChild>[] _children;

    public ChildPlan(ChildMapping<TParent, TChild> relation, ColumnCodec[] ownerIdentity, ChildSql sql, RelationalDialect dialect)
    {
        _relation = relation;
        _sql = sql;
        _rows = new RowAccess<TChild>(relation.Entity, sql, dialect);
        _backReferenceCount = ownerIdentity.Length;
        _linkCodecs = relation.KeyCodec is { } keyCodec ? ownerIdentity.Append(keyCodec).ToArray() : ownerIdentity;
        // 自前の ID が無い行は、 親の識別列を引き継ぐ
        _children = ChildPlan<TChild>.CreateAll(relation.Entity, _rows.IdCodecs.Length > 0 ? _rows.IdCodecs : _linkCodecs, sql, dialect);
    }

    public override async ValueTask<TParent> InsertAsync(DbSession session, TParent parent, object?[] parentIdentity)
    {
        if (_relation.IsReadOnly)
        {
            return parent;
        }
        var items = _relation.GetItems(parent);
        var originals = new List<ChildItem<TChild>>(items);
        var changed = false;
        for (var i = 0; i < items.Count; i++)
        {
            var original = items[i].Value
                ?? throw new NullcoDataException($"'{typeof(TParent).Name}' contains a null '{typeof(TChild).Name}'.");
            var link = LinkValues(parentIdentity, items[i].Key);
            var child = await _rows.InsertAsync(session, original, sql => BindLink(sql, link)).ConfigureAwait(false);
            if (_children.Length > 0)
            {
                var identity = IdentityOf(child, link);
                foreach (var nested in _children)
                {
                    child = await nested.InsertAsync(session, child, identity).ConfigureAwait(false);
                }
            }
            if (!ReferenceEquals(child, original))
            {
                items[i] = items[i] with { Value = child };
                changed = true;
            }
        }
        if (!changed)
        {
            return parent;
        }
        var updated = _relation.SetItems(parent, items);
        if (ReferenceEquals(updated, parent))
        {
            session.OnFailure(() => _relation.SetItems(parent, originals));
        }
        return updated;
    }

    public override async ValueTask LoadAsync(DbSession session, List<TParent> parents, List<object?[]> parentIdentities)
    {
        if (parents.Count == 0)
        {
            return;
        }
        var children = new List<TChild>();
        var links = new List<object?[]>();
        // 同じ親が複数回現れても、 別々の batch で子を二重に読まないようにする
        var distinct = parentIdentities.Distinct(IdentityComparer.Instance).ToList();
        for (var start = 0; start < distinct.Count; start += LoadBatchSize)
        {
            var count = Math.Min(LoadBatchSize, distinct.Count - start);
            var sql = BuildSelect(session, distinct.GetRange(start, count));
            var ordinals = Enumerable.Range(0, _relation.Entity.Columns.Length).ToArray();
            await session.QueryAsync(sql, reader =>
            {
                children.Add(_relation.Entity.Materialize(reader, ordinals));
                var link = new object?[_linkCodecs.Length];
                for (var i = 0; i < link.Length; i++)
                {
                    link[i] = _linkCodecs[i].Read(reader, ordinals.Length + i);
                }
                links.Add(link);
            }).ConfigureAwait(false);
        }

        if (_children.Length > 0)
        {
            var identities = new List<object?[]>(children.Count);
            for (var i = 0; i < children.Count; i++)
            {
                identities.Add(IdentityOf(children[i], links[i]));
            }
            foreach (var nested in _children)
            {
                await nested.LoadAsync(session, children, identities).ConfigureAwait(false);
            }
        }

        var byParent = new Dictionary<object?[], List<ChildItem<TChild>>>(IdentityComparer.Instance);
        for (var i = 0; i < children.Count; i++)
        {
            var parentIdentity = links[i];
            object? key = null;
            if (_relation.KeyCodec is not null)
            {
                key = parentIdentity[_backReferenceCount];
                parentIdentity = parentIdentity.Take(_backReferenceCount).ToArray();
            }
            if (!byParent.TryGetValue(parentIdentity, out var items))
            {
                byParent.Add(parentIdentity, items = new List<ChildItem<TChild>>());
            }
            items.Add(new ChildItem<TChild>(key, children[i]));
        }
        for (var i = 0; i < parents.Count; i++)
        {
            // 手書き SQL の JOIN などで同じ親が複数行になることがあるため、 list は共有しない
            var items = byParent.TryGetValue(parentIdentities[i], out var found)
                ? new List<ChildItem<TChild>>(found)
                : new List<ChildItem<TChild>>();
            parents[i] = _relation.SetItems(parents[i], items);
        }
    }

    public override async ValueTask DeleteAsync(DbSession session, ColumnCodec[] rootIdCodecs, object?[] rootId)
    {
        if (_relation.IsReadOnly)
        {
            return;
        }
        foreach (var nested in _children)
        {
            await nested.DeleteAsync(session, rootIdCodecs, rootId).ConfigureAwait(false);
        }
        var sql = session.Sql(_sql.Delete);
        for (var i = 0; i < rootId.Length; i++)
        {
            sql.Bind(_sql.RootParameters[i], rootIdCodecs[i], rootId[i]);
        }
        await session.ExecuteAsync(sql).ConfigureAwait(false);
    }

    public override async ValueTask DeleteAllAsync(DbSession session)
    {
        if (_relation.IsReadOnly)
        {
            return;
        }
        foreach (var nested in _children)
        {
            await nested.DeleteAllAsync(session).ConfigureAwait(false);
        }
        await session.ExecuteAsync(session.Sql(_sql.DeleteAll)).ConfigureAwait(false);
    }

    private SqlText BuildSelect(DbSession session, List<object?[]> parents)
        => KeyList.Select(session, _sql.SelectByParents, _sql.ParentCondition, _sql.LinkParameters, _linkCodecs, _backReferenceCount, parents);

    private void BindLink(SqlText sql, object?[] link)
    {
        for (var i = 0; i < link.Length; i++)
        {
            sql.Bind(_sql.LinkParameters[i], _linkCodecs[i], link[i]);
        }
    }

    private object?[] LinkValues(object?[] parentIdentity, object? key)
        => _relation.KeyCodec is null ? parentIdentity : parentIdentity.Append(key).ToArray();

    private object?[] IdentityOf(TChild child, object?[] link)
        => _rows.IdCodecs.Length > 0 ? _relation.Entity.GetId(child) : link;
}

/// <summary>複数の key を 1 つの SELECT に渡す。</summary>
internal static class KeyList
{
    /// <param name="session">実行に使う session。</param>
    /// <param name="select">生成された SELECT。 引数は key の並び。</param>
    /// <param name="condition">複合キー 1 件分の条件。 単一キーなら <c>null</c> で、 parameter 名の並びを渡す。</param>
    /// <param name="parameters">key の列ごとの parameter 名。 実際の名前には key の番号が付く。</param>
    /// <param name="codecs">key の列ごとの codec。</param>
    /// <param name="width">key の列の数。</param>
    /// <param name="keys">key の一覧。</param>
    public static SqlText Select(
        DbSession session,
        Func<string, string> select,
        Func<int, string>? condition,
        string[] parameters,
        ColumnCodec[] codecs,
        int width,
        List<object?[]> keys)
    {
        var sql = session.Sql(select(condition is null
            ? SqlStatement.ListOf(parameters[0], keys.Count)
            : string.Join(" OR ", Enumerable.Range(0, keys.Count).Select(condition))));
        for (var i = 0; i < keys.Count; i++)
        {
            for (var j = 0; j < width; j++)
            {
                sql.Bind(SqlStatement.Numbered(parameters[j], i), codecs[j], keys[i][j]);
            }
        }
        return sql;
    }
}

/// <summary>ID の値の並びを値として比較する。</summary>
internal sealed class IdentityComparer : IEqualityComparer<object?[]>
{
    public static IdentityComparer Instance { get; } = new();

    public bool Equals(object?[]? x, object?[]? y)
    {
        if (x is null || y is null || x.Length != y.Length)
        {
            return ReferenceEquals(x, y);
        }
        for (var i = 0; i < x.Length; i++)
        {
            if (!object.Equals(x[i], y[i]) && !(x[i] is byte[] left && y[i] is byte[] right && left.AsSpan().SequenceEqual(right)))
            {
                return false;
            }
        }
        return true;
    }

    public int GetHashCode(object?[] obj)
    {
        unchecked
        {
            var hash = 17;
            foreach (var value in obj)
            {
                // 配列の GetHashCode は参照ごとに違うため、 長さだけを使う
                hash = (hash * 31) + (value is byte[] bytes ? bytes.Length : value?.GetHashCode() ?? 0);
            }
            return hash;
        }
    }
}
