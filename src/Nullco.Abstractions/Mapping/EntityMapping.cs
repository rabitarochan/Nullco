using System;
using System.Collections.Generic;
using System.Data.Common;

namespace Nullco.Abstractions;

/// <summary>1 テーブル分の mapping。 reflection は使わず、 生成コードが全 delegate を渡す。</summary>
/// <typeparam name="TEntity">entity の型。</typeparam>
public sealed class EntityMapping<TEntity>
    where TEntity : class
{
    private readonly Func<DbDataReader, int[], TEntity> _materialize;
    private readonly Dictionary<string, ColumnMapping<TEntity>> _byPath;

    public EntityMapping(
        string? schema,
        string table,
        string keyColumnSuffix,
        ColumnMapping<TEntity>[] columns,
        Func<DbDataReader, int[], TEntity> materialize,
        ChildMapping<TEntity>[] children)
    {
        Schema = schema;
        Table = table;
        KeyColumnSuffix = keyColumnSuffix;
        Columns = columns;
        Children = children;
        _materialize = materialize;
        _byPath = new Dictionary<string, ColumnMapping<TEntity>>(columns.Length, StringComparer.Ordinal);
        foreach (var column in columns)
        {
            _byPath[column.Path] = column;
        }
        IdColumns = Array.FindAll(columns, static c => c.Is(ColumnRole.Id));
        VersionColumn = Array.Find(columns, static c => c.Is(ColumnRole.Version));
    }

    public string? Schema { get; }

    public string Table { get; }

    internal string KeyColumnSuffix { get; }

    internal ColumnMapping<TEntity>[] Columns { get; }

    internal ChildMapping<TEntity>[] Children { get; }

    internal ColumnMapping<TEntity>[] IdColumns { get; }

    internal ColumnMapping<TEntity>? VersionColumn { get; }

    internal ColumnMapping<TEntity> Resolve(string path)
        => _byPath.TryGetValue(path, out var column)
            ? column
            : throw new NullcoDataException($"Property '{path}' is not a mapped column of '{typeof(TEntity).Name}'.");

    internal TEntity Materialize(DbDataReader reader, int[] ordinals) => _materialize(reader, ordinals);

    internal object?[] GetId(TEntity entity) => Array.ConvertAll(IdColumns, c => c.Get(entity));

    /// <summary>採番前の ID かどうか。 <c>null</c>、 数値の 0、 空の Guid を未設定とみなす。</summary>
    internal bool IsIdUnset(TEntity entity)
    {
        foreach (var column in IdColumns)
        {
            if (!IsUnset(column.Get(entity)))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool IsUnset(object? value) => value switch
    {
        null => true,
        long v => v == 0,
        int v => v == 0,
        short v => v == 0,
        byte v => v == 0,
        ulong v => v == 0,
        uint v => v == 0,
        ushort v => v == 0,
        sbyte v => v == 0,
        decimal v => v == 0,
        Guid v => v == Guid.Empty,
        _ => false,
    };

    /// <summary>結果セットの列名から ordinal を引く。 手書き SQL の列順に依存しないために使う。</summary>
    internal int[] ResolveOrdinals(DbDataReader reader)
    {
        var byName = new Dictionary<string, int>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = reader.GetName(i);
            if (!byName.ContainsKey(name))
            {
                byName.Add(name, i);
            }
        }
        var ordinals = new int[Columns.Length];
        for (var i = 0; i < ordinals.Length; i++)
        {
            if (!byName.TryGetValue(Columns[i].Name, out ordinals[i]))
            {
                throw new NullcoDataException(
                    $"The result set has no column '{Columns[i].Name}' required by '{typeof(TEntity).Name}.{Columns[i].Path}'.");
            }
        }
        return ordinals;
    }
}

/// <summary>集約ルートの mapping と、 ID の型との橋渡し。</summary>
public sealed class AggregateMapping<T, TId>
    where T : class
{
    private readonly Func<TId, object?[]> _splitId;

    public AggregateMapping(RelationalDialect dialect, EntityMapping<T> root, Func<TId, object?[]> splitId)
    {
        Dialect = dialect;
        Root = root;
        _splitId = splitId;
        RootPlan = new RootPlan<T>(root, dialect);
    }

    public RelationalDialect Dialect { get; }

    public EntityMapping<T> Root { get; }

    internal RootPlan<T> RootPlan { get; }

    internal object?[] SplitId(TId id)
    {
        if (id is null) throw new ArgumentNullException(nameof(id));
        return _splitId(id);
    }
}
