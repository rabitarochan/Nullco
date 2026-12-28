using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary>子テーブルの列のうち、 entity に無いもの。 親への参照と、 List の index や Map の key。</summary>
internal sealed record LinkColumns(string[] Parameters, ColumnCodec[] Codecs, List<object?[]> Values);

/// <summary>1 テーブル分の行の読み書き。 ルートと子で共有する。</summary>
internal sealed class RowAccess<TEntity>(EntityMapping<TEntity> mapping, TableSql sql, RelationalDialect dialect)
    where TEntity : class
{
    // 1 文に渡す parameter の数。 往復を減らす効果は 200 から 400 で頭打ちになり、 それより多いと SQLite と SQL Server では
    // parameter の照合や SQL の解析が重くなって遅くなる
    private const int MaxInsertParameters = 400;

    private readonly ColumnMapping<TEntity>[] _insertColumns = Array.FindAll(mapping.Columns, static c => !c.Is(ColumnRole.ReadOnly));

    public ColumnCodec[] IdCodecs { get; } = Array.ConvertAll(mapping.IdColumns, static c => c.Codec);

    /// <summary>行を INSERT し、 採番された ID を <paramref name="entities"/> の要素に反映する。</summary>
    /// <remarks>DB が採番する行は、 採番結果と行の対応を確実にするため 1 行ずつ INSERT する。 それ以外の連続する行は 1 文にまとめる。</remarks>
    /// <param name="session">実行に使う session。</param>
    /// <param name="entities">保存する entity。</param>
    /// <param name="link">親への参照など、 entity に無い列。 ルートでは <c>null</c>。</param>
    public async ValueTask InsertAsync(DbSession session, List<TEntity> entities, LinkColumns? link = null)
    {
        var start = 0;
        for (var i = 0; i < entities.Count; i++)
        {
            if (mapping.IdColumns.Length != 1 || !mapping.IsIdUnset(entities[i]))
            {
                continue;
            }
            var id = mapping.IdColumns[0];
            if (sql.NextId is { } nextId)
            {
                entities[i] = session.Assign(id, entities[i], await session.ScalarAsync(session.Sql(nextId)).ConfigureAwait(false));
                continue;
            }
            await InsertRangeAsync(session, entities, start, i, link).ConfigureAwait(false);
            entities[i] = await InsertGeneratingIdAsync(session, entities[i], i, id, link).ConfigureAwait(false);
            start = i + 1;
        }
        await InsertRangeAsync(session, entities, start, entities.Count, link).ConfigureAwait(false);
    }

    private async ValueTask InsertRangeAsync(DbSession session, List<TEntity> entities, int start, int end, LinkColumns? link)
    {
        var width = _insertColumns.Length + (link?.Codecs.Length ?? 0);
        var size = width == 0 || sql.InsertRows is null ? 1 : Math.Max(1, MaxInsertParameters / width);
        for (; start < end; start += size)
        {
            var count = Math.Min(size, end - start);
            if (count == 1)
            {
                var single = session.Sql(sql.Insert);
                BindRow(single, entities[start], start, null, null, link);
                await session.ExecuteAsync(single).ConfigureAwait(false);
                continue;
            }
            var insert = session.Sql(sql.InsertRows!(string.Join(sql.InsertRowSeparator, Enumerable.Range(0, count).Select(sql.InsertRow!))));
            for (var i = 0; i < count; i++)
            {
                BindRow(insert, entities[start + i], start + i, i, null, link);
            }
            await session.ExecuteAsync(insert).ConfigureAwait(false);
        }
    }

    private async ValueTask<TEntity> InsertGeneratingIdAsync(DbSession session, TEntity entity, int index, ColumnMapping<TEntity> id, LinkColumns? link)
    {
        var insert = session.Sql(sql.InsertGeneratingId!);
        BindRow(insert, entity, index, null, id, link);
        var key = await ReadGeneratedKeyAsync(session, insert, id).ConfigureAwait(false);
        return session.Assign(id, entity, key
            ?? throw new NullcoDataException($"The database did not return a generated key for '{mapping.Table}.{id.Name}'."));
    }

    /// <param name="insert">値を渡す INSERT。</param>
    /// <param name="entity">1 行分の値。</param>
    /// <param name="index"><paramref name="link"/> の中での行の位置。</param>
    /// <param name="number">parameter 名に付ける番号。 1 行だけの INSERT では <c>null</c>。</param>
    /// <param name="generated">DB が採番するため、 値を渡さない列。</param>
    /// <param name="link">entity に無い列。</param>
    private void BindRow(SqlText insert, TEntity entity, int index, int? number, ColumnMapping<TEntity>? generated, LinkColumns? link)
    {
        foreach (var column in _insertColumns)
        {
            if (!ReferenceEquals(column, generated))
            {
                insert.Bind(NameOf(column.Parameter), column.Codec, column.Get(entity));
            }
        }
        if (link is not null)
        {
            var values = link.Values[index];
            for (var i = 0; i < values.Length; i++)
            {
                insert.Bind(NameOf(link.Parameters[i]), link.Codecs[i], values[i]);
            }
        }

        string NameOf(string parameter) => number is { } n ? SqlStatement.Numbered(parameter, n) : parameter;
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

    /// <summary>親の一覧に対する子行をまとめて INSERT する。 子の ID が採番された場合は、 <paramref name="parents"/> の要素を置き換える。</summary>
    public abstract ValueTask InsertAsync(DbSession session, List<TParent> parents, List<object?[]> parentIdentities);

    /// <summary>親の一覧に対する子を 1 query でまとめて読み、 <paramref name="parents"/> の要素を置き換える。</summary>
    public abstract ValueTask LoadAsync(DbSession session, List<TParent> parents, List<object?[]> parentIdentities);

    /// <summary>指定した集約ルートに属する行を、 末端から順に削除する。</summary>
    public abstract ValueTask DeleteAsync(DbSession session, ColumnCodec[] rootIdCodecs, List<object?[]> rootIds);

    /// <summary>全集約の子行を、 末端から順に削除する。</summary>
    public abstract ValueTask DeleteAllAsync(DbSession session);
}

internal sealed class ChildPlan<TParent, TChild> : ChildPlan<TParent>
    where TParent : class
    where TChild : class
{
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

    public override async ValueTask InsertAsync(DbSession session, List<TParent> parents, List<object?[]> parentIdentities)
    {
        if (_relation.IsReadOnly)
        {
            return;
        }
        var itemsByParent = new List<List<ChildItem<TChild>>>(parents.Count);
        var children = new List<TChild>();
        var links = new List<object?[]>();
        for (var i = 0; i < parents.Count; i++)
        {
            var items = _relation.GetItems(parents[i]);
            itemsByParent.Add(items);
            foreach (var item in items)
            {
                children.Add(item.Value ?? throw new NullcoDataException($"'{typeof(TParent).Name}' contains a null '{typeof(TChild).Name}'."));
                links.Add(LinkValues(parentIdentities[i], item.Key));
            }
        }
        if (children.Count == 0)
        {
            return;
        }

        // set の要素が record なら、 採番された ID を入れると hash が変わり、 set から見つからなくなる。
        // 変わった set は、 保存の後と、 失敗して ID を元に戻した後に入れ直す
        var hashes = _relation.KeyCodec is null ? children.ConvertAll(static child => child.GetHashCode()) : null;
        var rebuilt = new List<(TParent Parent, List<ChildItem<TChild>> Items)>();
        session.OnFailure(() =>
        {
            foreach (var (parent, items) in rebuilt) _relation.SetItems(parent, items);
        });

        await _rows.InsertAsync(session, children, new LinkColumns(_sql.LinkParameters, _linkCodecs, links)).ConfigureAwait(false);
        if (_children.Length > 0)
        {
            var identities = new List<object?[]>(children.Count);
            for (var i = 0; i < children.Count; i++)
            {
                identities.Add(IdentityOf(children[i], links[i]));
            }
            foreach (var nested in _children)
            {
                await nested.InsertAsync(session, children, identities).ConfigureAwait(false);
            }
        }

        var next = 0;
        for (var i = 0; i < parents.Count; i++)
        {
            parents[i] = ReplaceItems(session, parents[i], itemsByParent[i], children, next, hashes, rebuilt);
            next += itemsByParent[i].Count;
        }
    }

    /// <summary>採番などで別の instance になった子や、 hash が変わった子があれば、 親に設定し直す。</summary>
    private TParent ReplaceItems(DbSession session, TParent parent, List<ChildItem<TChild>> originals, List<TChild> children, int start,
        List<int>? hashes, List<(TParent Parent, List<ChildItem<TChild>> Items)> rebuilt)
    {
        List<ChildItem<TChild>>? items = null;
        for (var i = 0; i < originals.Count; i++)
        {
            if (!ReferenceEquals(originals[i].Value, children[start + i]))
            {
                items ??= new List<ChildItem<TChild>>(originals);
                items[i] = items[i] with { Value = children[start + i] };
            }
            else if (hashes is not null && hashes[start + i] != children[start + i].GetHashCode())
            {
                items ??= new List<ChildItem<TChild>>(originals);
            }
        }
        if (items is null)
        {
            return parent;
        }
        var updated = _relation.SetItems(parent, items);
        if (ReferenceEquals(updated, parent))
        {
            session.OnFailure(() => _relation.SetItems(parent, originals));
            if (hashes is not null) rebuilt.Add((parent, originals));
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
        for (var start = 0; start < distinct.Count; start += KeyList.BatchSize)
        {
            var count = Math.Min(KeyList.BatchSize, distinct.Count - start);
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

    public override async ValueTask DeleteAsync(DbSession session, ColumnCodec[] rootIdCodecs, List<object?[]> rootIds)
    {
        if (_relation.IsReadOnly)
        {
            return;
        }
        foreach (var nested in _children)
        {
            await nested.DeleteAsync(session, rootIdCodecs, rootIds).ConfigureAwait(false);
        }
        await KeyList.DeleteAsync(session, _sql.Delete, _sql.DeleteByRoots, _sql.RootCondition, _sql.RootParameters, rootIdCodecs, rootIds).ConfigureAwait(false);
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
        => KeyList.Render(session, _sql.SelectByParents, _sql.ParentCondition, _sql.LinkParameters, _linkCodecs, _backReferenceCount, parents);

    private object?[] LinkValues(object?[] parentIdentity, object? key)
        => _relation.KeyCodec is null ? parentIdentity : parentIdentity.Append(key).ToArray();

    private object?[] IdentityOf(TChild child, object?[] link)
        => _rows.IdCodecs.Length > 0 ? _relation.Entity.GetId(child) : link;
}

/// <summary>複数の key を 1 つの文に渡す。</summary>
internal static class KeyList
{
    /// <summary>1 文に渡す key の数。 SQL Server の上限 (2100 parameter) に、 複合キーでも収まる。</summary>
    public const int BatchSize = 400;

    /// <summary>key に一致する行を削除し、 行数を返す。</summary>
    /// <param name="session">実行に使う session。</param>
    /// <param name="single">key が 1 つのときの DELETE。</param>
    /// <param name="many">key が複数のときの DELETE。 引数は <see cref="Render"/> と同じ。</param>
    /// <param name="condition">複合キー 1 件分の条件。</param>
    /// <param name="parameters">key の列ごとの parameter 名。</param>
    /// <param name="codecs">key の列ごとの codec。</param>
    /// <param name="keys">key の一覧。</param>
    public static async ValueTask<long> DeleteAsync(
        DbSession session,
        string single,
        Func<string, string> many,
        Func<int, string>? condition,
        string[] parameters,
        ColumnCodec[] codecs,
        List<object?[]> keys)
    {
        long affected = 0;
        for (var start = 0; start < keys.Count; start += BatchSize)
        {
            var batch = keys.GetRange(start, Math.Min(BatchSize, keys.Count - start));
            SqlText sql;
            if (batch.Count == 1)
            {
                sql = session.Sql(single);
                for (var i = 0; i < parameters.Length; i++)
                {
                    sql.Bind(parameters[i], codecs[i], batch[0][i]);
                }
            }
            else
            {
                sql = Render(session, many, condition, parameters, codecs, parameters.Length, batch);
            }
            affected += await session.ExecuteAsync(sql).ConfigureAwait(false);
        }
        return affected;
    }

    /// <param name="session">実行に使う session。</param>
    /// <param name="statement">生成された文。 引数は key の並び。</param>
    /// <param name="condition">複合キー 1 件分の条件。 単一キーなら <c>null</c> で、 parameter 名の並びを渡す。</param>
    /// <param name="parameters">key の列ごとの parameter 名。 実際の名前には key の番号が付く。</param>
    /// <param name="codecs">key の列ごとの codec。</param>
    /// <param name="width">key の列の数。</param>
    /// <param name="keys">key の一覧。</param>
    public static SqlText Render(
        DbSession session,
        Func<string, string> statement,
        Func<int, string>? condition,
        string[] parameters,
        ColumnCodec[] codecs,
        int width,
        List<object?[]> keys)
    {
        var sql = session.Sql(statement(condition is null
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
