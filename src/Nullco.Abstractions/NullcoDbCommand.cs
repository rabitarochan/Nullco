using System;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Reflection;

namespace Nullco.Abstractions;

/// <summary>生成コード用。 <see cref="DbCommand"/> の driver ごとの差を吸収する。</summary>
public static class NullcoDbCommand
{
    private static readonly ConcurrentDictionary<Type, Action<DbCommand>?> Setters = new();

    /// <summary>
    /// ODP.NET の <c>BindByName</c> を有効にする。 既定では parameter が名前ではなく追加順に対応し、 順序が違うと別の値が入る。
    /// ODP.NET を直接参照しないため reflection で設定する。 このプロパティを持たない command では何もしない。
    /// </summary>
    public static void BindByName(DbCommand command)
        => Setters.GetOrAdd(command.GetType(), CreateSetter)?.Invoke(command);

    private static Action<DbCommand>? CreateSetter(Type type)
    {
        var property = type.GetProperty("BindByName", BindingFlags.Instance | BindingFlags.Public);
        return property is { CanWrite: true } && property.PropertyType == typeof(bool)
            ? command => property.SetValue(command, true)
            : null;
    }
}
