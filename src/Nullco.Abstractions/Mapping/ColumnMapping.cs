using System;
using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Nullco.Abstractions;

/// <summary>集約 mapping における列の役割。</summary>
[Flags]
public enum ColumnRole
{
    None = 0,
    Id = 1,
    Version = 2,
    ReadOnly = 4,
    InsertOnly = 8,
    CreatedDate = 16,
    LastModifiedDate = 32,
    CreatedBy = 64,
    LastModifiedBy = 128,
}

/// <summary>CLR 値と DB 値の変換。 生成コードが dialect と TypeHandler に応じた delegate を渡す。</summary>
public sealed class ColumnCodec(
    Type clrType,
    Func<DbDataReader, int, object> read,
    Action<DbParameter, object> bind,
    DbType nullDbType = DbType.Object)
{
    internal static ColumnCodec Int32 { get; } = new(
        typeof(int),
        static (reader, ordinal) => Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture),
        static (parameter, value) => parameter.Value = value);

    internal static ColumnCodec Text { get; } = new(
        typeof(string),
        static (reader, ordinal) => reader.GetString(ordinal),
        static (parameter, value) => parameter.Value = value);

    public Type ClrType { get; } = clrType;

    internal object? Read(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : read(reader, ordinal);

    internal void Bind(DbParameter parameter, object? value)
    {
        if (value is null)
        {
            // SQL Server は型なし NULL を nvarchar とみなし、 varbinary への暗黙変換に失敗する
            if (nullDbType == DbType.Binary)
            {
                parameter.DbType = nullDbType;
            }
            parameter.Value = DBNull.Value;
            return;
        }
        bind(parameter, Coerce(value));
    }

    /// <summary>Criteria や採番結果など、 静的型の保証がない値を列の CLR 型に揃える。</summary>
    internal object Coerce(object value)
    {
        if (value.GetType() == ClrType || ClrType.IsInstanceOfType(value))
        {
            return value;
        }
        if (value is IAggregateReference { Id: { } id })
        {
            return Coerce(id);
        }
        try
        {
            if (ClrType.IsEnum)
            {
                return value is string name ? Enum.Parse(ClrType, name) : Enum.ToObject(ClrType, value);
            }
            if (ClrType == typeof(Guid) && value is string text)
            {
                return Guid.Parse(text);
            }
            if (ClrType == typeof(Guid) && value is byte[] { Length: 16 } bytes)
            {
                return new Guid(bytes);
            }
            return Convert.ChangeType(value, ClrType, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException or ArgumentException)
        {
            throw new NullcoDataException($"Cannot convert a value of type '{value.GetType()}' to '{ClrType}'.", ex);
        }
    }
}

/// <summary>1 列分の mapping。 埋め込みプロパティは <paramref name="path"/> が <c>Address.City</c> の形になる。</summary>
public sealed class ColumnMapping<TEntity>(
    string name,
    string path,
    string parameter,
    ColumnRole role,
    bool isNullable,
    ColumnCodec codec,
    Func<TEntity, object?> get,
    Func<TEntity, object?, TEntity>? with = null,
    string? sequence = null)
{
    public string Name { get; } = name;

    public string Path { get; } = path;

    /// <summary>生成された SQL でこの列の値を渡す parameter の名前。</summary>
    internal string Parameter { get; } = parameter;

    public ColumnRole Role { get; } = role;

    internal bool IsNullable { get; } = isNullable;

    internal ColumnCodec Codec { get; } = codec;

    internal string? Sequence { get; } = sequence;

    internal bool CanSet => with is not null;

    internal bool Is(ColumnRole flag) => (Role & flag) != 0;

    internal object? Get(TEntity entity) => get(entity);

    /// <summary>値を設定した entity を返す。 record では新しい instance になる。</summary>
    internal TEntity With(TEntity entity, object? value)
    {
        if (with is null)
        {
            throw new NullcoDataException($"Property '{typeof(TEntity).Name}.{Path}' has no accessible setter, so Nullco cannot assign it.");
        }
        return with(entity, value is null ? null : Codec.Coerce(value));
    }
}
