using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary>行を識別する列 1 つ。 子テーブルの back reference にも同じ codec を使う。</summary>
internal readonly record struct KeyPart(string Name, ColumnCodec Codec);

/// <summary>集約内の 1 テーブル。 子テーブルから見た親としての情報を持つ。</summary>
internal abstract class OwnerPlan(RelationalDialect dialect, string? schema, string table, string keyColumnSuffix)
{
    public RelationalDialect Dialect { get; } = dialect;

    public string Table { get; } = table;

    public string QuotedTable { get; } = dialect.QuoteTable(schema, table);

    public string KeyColumnSuffix { get; } = keyColumnSuffix;

    /// <summary>このテーブルの行を参照する子テーブル側の列。 既定名は Spring Data JDBC と同じく親テーブル名。</summary>
    public abstract KeyPart[] DefaultBackReferences { get; }

    /// <summary>
    /// 「<paramref name="table"/> の <paramref name="columns"/> がこのテーブルの行を参照し、 かつその行が指定の集約ルートに属する」条件を追加する。
    /// </summary>
    public abstract void AppendBelongsToRoot(SqlText sql, string table, KeyPart[] columns, object?[] rootId);

    protected static KeyPart[] BackReferencesTo(string table, IReadOnlyList<KeyPart> id)
        => id.Count == 1
            ? new[] { new KeyPart(table, id[0].Codec) }
            : id.Select(p => new KeyPart(table + "_" + p.Name, p.Codec)).ToArray();
}

/// <summary>1 テーブル分の行の読み書き。 ルートと子で共有する。</summary>
internal sealed class RowAccess<TEntity>(EntityMapping<TEntity> mapping, RelationalDialect dialect)
    where TEntity : class
{
    private readonly string _quotedTable = dialect.QuoteTable(mapping.Schema, mapping.Table);

    public KeyPart[] IdParts { get; } = Array.ConvertAll(mapping.IdColumns, static c => new KeyPart(c.Name, c.Codec));

    public string SelectList(string? qualifier = null)
        => string.Join(", ", mapping.Columns.Select(c => qualifier is null
            ? dialect.Quote(c.Name)
            : qualifier + "." + dialect.Quote(c.Name)));

    /// <summary>1 行を INSERT し、 採番された ID を反映した entity を返す。</summary>
    public async ValueTask<TEntity> InsertAsync(DbSession session, TEntity entity, KeyPart[] extraColumns, object?[] extraValues)
    {
        ColumnMapping<TEntity>? generated = null;
        var hasExplicitId = false;
        if (mapping.IdColumns.Length == 1)
        {
            var id = mapping.IdColumns[0];
            if (!mapping.IsIdUnset(entity))
            {
                hasExplicitId = true;
            }
            else if (id.Sequence is { } sequence)
            {
                var next = await session.ScalarAsync(session.Sql().Append(dialect.NextSequenceValue(QuoteSequence(sequence)))).ConfigureAwait(false);
                entity = session.Assign(id, entity, next);
                hasExplicitId = true;
            }
            else
            {
                generated = id;
            }
        }

        var names = new List<string>();
        var values = new List<(ColumnCodec Codec, object? Value)>();
        foreach (var column in mapping.Columns)
        {
            if (column.Is(ColumnRole.ReadOnly) || ReferenceEquals(column, generated))
            {
                continue;
            }
            names.Add(dialect.Quote(column.Name));
            values.Add((column.Codec, column.Get(entity)));
        }
        for (var i = 0; i < extraColumns.Length; i++)
        {
            names.Add(dialect.Quote(extraColumns[i].Name));
            values.Add((extraColumns[i].Codec, extraValues[i]));
        }

        var strategy = dialect.KeyStrategy;
        var sql = session.Sql().Append("INSERT INTO ").Append(_quotedTable);
        var output = generated is not null && strategy == GeneratedKeyStrategy.OutputClause
            ? " OUTPUT INSERTED." + dialect.Quote(generated.Name)
            : string.Empty;
        if (names.Count == 0)
        {
            if (strategy == GeneratedKeyStrategy.ReturningIntoParameter)
            {
                // Oracle に DEFAULT VALUES 構文は無い
                sql.Append(" (").Append(dialect.Quote(mapping.Columns[0].Name)).Append(") VALUES (DEFAULT)");
            }
            else
            {
                sql.Append(output).Append(dialect.InsertDefaultValues);
            }
        }
        else
        {
            sql.Append(" (").Append(string.Join(", ", names)).Append(")").Append(output).Append(" VALUES (");
            for (var i = 0; i < values.Count; i++)
            {
                if (i > 0) sql.Append(", ");
                sql.AppendParameter(values[i].Codec, values[i].Value);
            }
            sql.Append(")");
        }

        if (generated is null)
        {
            if (hasExplicitId && IsIntegral(mapping.IdColumns[0].Codec.ClrType))
            {
                var plain = sql.Builder.ToString();
                sql.Builder.Clear().Append(dialect.WrapInsertWithExplicitId(plain, _quotedTable));
            }
            await session.ExecuteAsync(sql).ConfigureAwait(false);
            return entity;
        }

        var key = await ReadGeneratedKeyAsync(session, sql, generated, strategy).ConfigureAwait(false);
        return session.Assign(generated, entity, key
            ?? throw new NullcoDataException($"The database did not return a generated key for '{mapping.Table}.{generated.Name}'."));
    }

    private async ValueTask<object?> ReadGeneratedKeyAsync(DbSession session, SqlText sql, ColumnMapping<TEntity> column, GeneratedKeyStrategy strategy)
    {
        switch (strategy)
        {
            case GeneratedKeyStrategy.LastInsertId:
                sql.Append("; SELECT LAST_INSERT_ID()");
                return await session.ScalarAsync(sql).ConfigureAwait(false);
            case GeneratedKeyStrategy.ReturningIntoParameter:
                sql.Append(" RETURNING ").Append(dialect.Quote(column.Name)).Append(" INTO ").Append(dialect.ParameterPrefix).Append("generated_id");
                return await session.ExecuteWithOutputAsync(sql, command => CreateKeyParameter(command, column.Codec.ClrType)).ConfigureAwait(false);
            case GeneratedKeyStrategy.ReturningClause:
                sql.Append(" RETURNING ").Append(dialect.Quote(column.Name));
                break;
        }
        object? key = null;
        await session.QueryAsync(sql, reader => key = column.Codec.Read(reader, 0)).ConfigureAwait(false);
        return key;
    }

    private DbParameter CreateKeyParameter(DbCommand command, Type clrType)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = dialect.ParameterPrefix + "generated_id";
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

    private string QuoteSequence(string sequence)
        => string.Join(".", sequence.Split('.').Select(dialect.Quote));

    private static bool IsIntegral(Type type)
        => type == typeof(long) || type == typeof(int) || type == typeof(short) || type == typeof(byte)
            || type == typeof(ulong) || type == typeof(uint) || type == typeof(ushort) || type == typeof(sbyte);
}

/// <summary>集約ルートのテーブル。</summary>
internal sealed class RootPlan<T> : OwnerPlan
    where T : class
{
    public RootPlan(EntityMapping<T> mapping, RelationalDialect dialect)
        : base(dialect, mapping.Schema, mapping.Table, mapping.KeyColumnSuffix)
    {
        Rows = new RowAccess<T>(mapping, dialect);
        DefaultBackReferences = BackReferencesTo(mapping.Table, Rows.IdParts);
        Children = Array.ConvertAll(mapping.Children, c => c.CreatePlan(this, dialect));
    }

    public RowAccess<T> Rows { get; }

    public ChildPlan<T>[] Children { get; }

    public override KeyPart[] DefaultBackReferences { get; }

    public override void AppendBelongsToRoot(SqlText sql, string table, KeyPart[] columns, object?[] rootId)
    {
        for (var i = 0; i < columns.Length; i++)
        {
            if (i > 0) sql.Append(" AND ");
            sql.AppendColumn(table, columns[i].Name).Append(" = ").AppendParameter(columns[i].Codec, rootId[i]);
        }
    }
}

/// <summary>子テーブルの操作。 親の型だけが見える形で <see cref="OwnerPlan"/> の木を辿る。</summary>
internal abstract class ChildPlan<TParent>(RelationalDialect dialect, string? schema, string table, string keyColumnSuffix)
    : OwnerPlan(dialect, schema, table, keyColumnSuffix)
    where TParent : class
{
    /// <summary>子行を INSERT する。 子の ID が採番された場合は、 反映済みの親を返す。</summary>
    public abstract ValueTask<TParent> InsertAsync(DbSession session, TParent parent, object?[] parentIdentity);

    /// <summary>親の一覧に対する子を 1 query でまとめて読み、 <paramref name="parents"/> の要素を置き換える。</summary>
    public abstract ValueTask LoadAsync(DbSession session, List<TParent> parents, List<object?[]> parentIdentities);

    /// <summary>指定した集約ルートに属する行を、 末端から順に削除する。</summary>
    public abstract ValueTask DeleteAsync(DbSession session, object?[] rootId);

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
    private readonly OwnerPlan _owner;
    private readonly RowAccess<TChild> _rows;
    private readonly KeyPart[] _backReferences;
    private readonly KeyPart? _key;
    private readonly KeyPart[] _linkColumns;
    private readonly ChildPlan<TChild>[] _children;

    public ChildPlan(ChildMapping<TParent, TChild> relation, OwnerPlan owner, RelationalDialect dialect)
        : base(dialect, relation.Entity.Schema, relation.Entity.Table, relation.Entity.KeyColumnSuffix)
    {
        _relation = relation;
        _owner = owner;
        _rows = new RowAccess<TChild>(relation.Entity, dialect);

        _backReferences = (KeyPart[])owner.DefaultBackReferences.Clone();
        if (relation.IdColumn is { } idColumn)
        {
            if (_backReferences.Length > 1)
            {
                throw new NullcoDataException(
                    $"'{relation.Entity.Table}' references its parent with {_backReferences.Length} columns, so a single IdColumn '{idColumn}' cannot be applied.");
            }
            _backReferences[0] = _backReferences[0] with { Name = idColumn };
        }
        if (relation.KeyCodec is { } keyCodec)
        {
            _key = new KeyPart(relation.KeyColumn ?? owner.Table + owner.KeyColumnSuffix, keyCodec);
        }
        _linkColumns = _key is { } key ? _backReferences.Append(key).ToArray() : _backReferences;

        DefaultBackReferences = _rows.IdParts.Length > 0
            ? BackReferencesTo(Table, _rows.IdParts)
            : _linkColumns;
        _children = Array.ConvertAll(relation.Entity.Children, c => c.CreatePlan(this, dialect));
    }

    public override KeyPart[] DefaultBackReferences { get; }

    public override void AppendBelongsToRoot(SqlText sql, string table, KeyPart[] columns, object?[] rootId)
    {
        if (_rows.IdParts.Length == 0)
        {
            // 自前の ID が無い行は親の識別列を引き継いでいるので、 先頭部分がそのまま親への参照になる
            _owner.AppendBelongsToRoot(sql, table, columns.Take(_backReferences.Length).ToArray(), rootId);
            return;
        }
        sql.Append("EXISTS (SELECT 1 FROM ").Append(QuotedTable).Append(" WHERE ");
        for (var i = 0; i < columns.Length; i++)
        {
            sql.AppendColumn(QuotedTable, _rows.IdParts[i].Name).Append(" = ").AppendColumn(table, columns[i].Name).Append(" AND ");
        }
        _owner.AppendBelongsToRoot(sql, QuotedTable, _backReferences, rootId);
        sql.Append(")");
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
            var child = await _rows.InsertAsync(session, original, _linkColumns, link).ConfigureAwait(false);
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
            var sql = BuildSelect(session, distinct, start, count);
            var ordinals = Enumerable.Range(0, _relation.Entity.Columns.Length).ToArray();
            await session.QueryAsync(sql, reader =>
            {
                children.Add(_relation.Entity.Materialize(reader, ordinals));
                var link = new object?[_linkColumns.Length];
                for (var i = 0; i < link.Length; i++)
                {
                    link[i] = _linkColumns[i].Codec.Read(reader, ordinals.Length + i);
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
            if (_key is not null)
            {
                key = parentIdentity[_backReferences.Length];
                parentIdentity = parentIdentity.Take(_backReferences.Length).ToArray();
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

    public override async ValueTask DeleteAsync(DbSession session, object?[] rootId)
    {
        if (_relation.IsReadOnly)
        {
            return;
        }
        foreach (var nested in _children)
        {
            await nested.DeleteAsync(session, rootId).ConfigureAwait(false);
        }
        var sql = session.Sql().Append("DELETE FROM ").Append(QuotedTable).Append(" WHERE ");
        _owner.AppendBelongsToRoot(sql, QuotedTable, _backReferences, rootId);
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
        var sql = session.Sql().Append("DELETE FROM ").Append(QuotedTable).Append(" WHERE ")
            .AppendColumn(QuotedTable, _backReferences[0].Name).Append(" IS NOT NULL");
        await session.ExecuteAsync(sql).ConfigureAwait(false);
    }

    private SqlText BuildSelect(DbSession session, List<object?[]> parentIdentities, int start, int count)
    {
        var sql = session.Sql().Append("SELECT ").Append(_rows.SelectList());
        for (var i = 0; i < _linkColumns.Length; i++)
        {
            if (i > 0 || _relation.Entity.Columns.Length > 0) sql.Append(", ");
            sql.Append(Dialect.Quote(_linkColumns[i].Name));
        }
        sql.Append(" FROM ").Append(QuotedTable).Append(" WHERE ");
        if (_backReferences.Length == 1)
        {
            sql.Append(Dialect.Quote(_backReferences[0].Name)).Append(" IN (");
            for (var i = 0; i < count; i++)
            {
                if (i > 0) sql.Append(", ");
                sql.AppendParameter(_backReferences[0].Codec, parentIdentities[start + i][0]);
            }
            sql.Append(")");
        }
        else
        {
            for (var i = 0; i < count; i++)
            {
                sql.Append(i > 0 ? " OR (" : "(");
                for (var j = 0; j < _backReferences.Length; j++)
                {
                    if (j > 0) sql.Append(" AND ");
                    sql.Append(Dialect.Quote(_backReferences[j].Name)).Append(" = ")
                        .AppendParameter(_backReferences[j].Codec, parentIdentities[start + i][j]);
                }
                sql.Append(")");
            }
        }
        if (_key is { } key)
        {
            sql.Append(" ORDER BY ").Append(Dialect.Quote(key.Name));
        }
        return sql;
    }

    private object?[] LinkValues(object?[] parentIdentity, object? key)
        => _key is null ? parentIdentity : parentIdentity.Append(key).ToArray();

    private object?[] IdentityOf(TChild child, object?[] link)
        => _rows.IdParts.Length > 0 ? _relation.Entity.GetId(child) : link;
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
