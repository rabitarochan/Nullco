using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Nullco.Abstractions;

/// <summary>
/// v3.4 hotfix: provider-specific <see cref="DbParameter"/> (<c>SqlParameter</c>, <c>NpgsqlParameter</c>,
/// <c>OracleParameter</c> 等) は内部に owning <see cref="DbParameterCollection"/> への参照
/// (Microsoft.Data.SqlClient なら <c>SqlParameter._parent</c> field) を持っており、 同じ instance を
/// 複数 command で使い回すと <c>Add</c> 時に
/// 「<c>SqlParameter は既に別の SqlParameterCollection に含まれています</c>」例外を投げる
/// ADO.NET の不可思議仕様がある (<c>DbCommand</c> が dispose されても owning ref は自動 clear されない)。
/// <para>
/// 本 helper は reflection で内部 Parent member (field <c>_parent</c> / <c>parent</c> / property <c>Parent</c>) を
/// 読み、 もし <see cref="DbParameter"/> が既に別 collection に attach 済なら先に <c>Remove</c> し、
/// その後で新 command に <c>Add</c> する。 caller が同じ <see cref="DbParameter"/> instance を
/// 複数 command で安全に使い回せるようにする。
/// </para>
/// <para>
/// 探索結果は <see cref="ConcurrentDictionary{TKey,TValue}"/> で type 単位 cache しているため、
/// 2 回目以降の SafeAdd は reflection cost なしで動作する。
/// </para>
/// <para>
/// generator は <c>[NullcoOutput] DbParameter</c> 引数 (ユーザー提供の DbParameter) を bind する際に
/// <see cref="SafeAdd(DbCommand, DbParameter)"/> を経由する emit を行う。 generator 自身が
/// <see cref="Add"/> で作る parameter は影響しない (常に新規 instance なので owning ref は null)。
/// </para>
/// </summary>
public static class NullcoDbParameter
{
    // 型ごとの Parent accessor cache。
    // value が null の場合は「Parent 相当の member が見つからなかった」ことを意味する。
    private static readonly ConcurrentDictionary<Type, Func<DbParameter, object?>?> _parentAccessorCache
        = new();

    /// <summary>
    /// <paramref name="parameter"/> を <paramref name="command"/> の Parameters collection に Add する。
    /// 既に別 collection に attach されていれば先に Remove する (ReferenceEquals で同じ collection の場合は no-op skip)。
    /// </summary>
    /// <param name="command">追加先 <see cref="DbCommand"/>。 null 不可。</param>
    /// <param name="parameter">追加する <see cref="DbParameter"/>。 null 不可。</param>
    /// <exception cref="ArgumentNullException"><paramref name="command"/> または <paramref name="parameter"/> が <c>null</c>。</exception>
    public static void SafeAdd(DbCommand command, DbParameter parameter)
    {
        if (command == null) throw new ArgumentNullException(nameof(command));
        if (parameter == null) throw new ArgumentNullException(nameof(parameter));

        var accessor = _parentAccessorCache.GetOrAdd(parameter.GetType(), BuildParentAccessor);
        if (accessor != null)
        {
            var owner = accessor(parameter);
            if (owner is DbParameterCollection prev
                && !ReferenceEquals(prev, command.Parameters))
            {
                // 別 collection に attach 済 → detach してから新 collection に Add
                prev.Remove(parameter);
            }
        }

        command.Parameters.Add(parameter);
    }

    /// <summary>名前と値を指定して parameter を追加する。 <c>null</c> は <see cref="DBNull"/> として渡す。</summary>
    public static void Add(DbCommand command, string name, object? value)
    {
        if (command == null) throw new ArgumentNullException(nameof(command));

        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    /// <summary>名前と値を指定して parameter を追加する。 <c>null</c> には型を付ける。</summary>
    /// <param name="nullType">値が <c>null</c> のときの型。 値からは型が分からないため指定する。</param>
    public static void Add(DbCommand command, string name, object? value, DbType nullType)
    {
        if (value is not null)
        {
            Add(command, name, value);
            return;
        }
        if (command == null) throw new ArgumentNullException(nameof(command));

        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = nullType;
        parameter.Value = DBNull.Value;
        command.Parameters.Add(parameter);
    }

    /// <summary>値の渡し方を <paramref name="handler"/> に任せて parameter を追加する。</summary>
    public static void Add<T>(DbCommand command, string name, T? value, INullcoTypeHandler<T> handler)
        where T : class
    {
        var parameter = Create(command, name, handler);
        if (value is null) parameter.Value = DBNull.Value;
        else handler.Set(parameter, value);
        command.Parameters.Add(parameter);
    }

    /// <inheritdoc cref="Add{T}(DbCommand, string, T, INullcoTypeHandler{T})"/>
    public static void Add<T>(DbCommand command, string name, T? value, INullcoTypeHandler<T> handler)
        where T : struct
    {
        var parameter = Create(command, name, handler);
        if (value is null) parameter.Value = DBNull.Value;
        else handler.Set(parameter, value.Value);
        command.Parameters.Add(parameter);
    }

    private static DbParameter Create<T>(DbCommand command, string name, INullcoTypeHandler<T> handler)
    {
        if (command == null) throw new ArgumentNullException(nameof(command));

        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = handler.TargetDbType;
        return parameter;
    }

    /// <summary>IN 句の値を <c>{prefix}0</c>、 <c>{prefix}1</c> … という名前で追加する。 名前の並びは <see cref="ListNames"/> と揃う。</summary>
    public static void AddList<T>(DbCommand command, string prefix, IReadOnlyList<T> values)
    {
        if (values == null) throw new ArgumentNullException(nameof(values));

        for (var i = 0; i < values.Count; i++)
        {
            Add(command, prefix + i.ToString(CultureInfo.InvariantCulture), values[i]);
        }
    }

    /// <summary>各値を <paramref name="convert"/> で変換して、 IN 句の値を追加する。</summary>
    public static void AddList<T>(DbCommand command, string prefix, IReadOnlyList<T> values, Func<T, object?> convert)
    {
        if (values == null) throw new ArgumentNullException(nameof(values));
        if (convert == null) throw new ArgumentNullException(nameof(convert));

        for (var i = 0; i < values.Count; i++)
        {
            Add(command, prefix + i.ToString(CultureInfo.InvariantCulture), values[i] is null ? null : convert(values[i]));
        }
    }

    /// <summary>値の渡し方を <paramref name="handler"/> に任せて、 IN 句の値を追加する。</summary>
    public static void AddList<T>(DbCommand command, string prefix, IReadOnlyList<T> values, INullcoTypeHandler<T> handler)
    {
        if (values == null) throw new ArgumentNullException(nameof(values));

        for (var i = 0; i < values.Count; i++)
        {
            var parameter = Create(command, prefix + i.ToString(CultureInfo.InvariantCulture), handler);
            if (values[i] is null) parameter.Value = DBNull.Value;
            else handler.Set(parameter, values[i]);
            command.Parameters.Add(parameter);
        }
    }

    /// <inheritdoc cref="AddList{T}(DbCommand, string, IReadOnlyList{T}, INullcoTypeHandler{T})"/>
    public static void AddList<T>(DbCommand command, string prefix, IReadOnlyList<T?> values, INullcoTypeHandler<T> handler)
        where T : struct
    {
        if (values == null) throw new ArgumentNullException(nameof(values));

        for (var i = 0; i < values.Count; i++)
        {
            Add(command, prefix + i.ToString(CultureInfo.InvariantCulture), values[i], handler);
        }
    }

    /// <summary>LIKE の <c>%</c> と <c>_</c> を文字として扱わせる。 SQL には <c>ESCAPE '!'</c> を付ける。 <c>null</c> は空文字列になる。</summary>
    /// <param name="value">利用者が渡した文字列。</param>
    /// <param name="escapeBrackets"><c>[</c> も特別に扱う SQL Server なら <c>true</c>。</param>
    public static string EscapeLike(string? value, bool escapeBrackets = false)
    {
        var escaped = (value ?? string.Empty).Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");
        return escapeBrackets ? escaped.Replace("[", "![") : escaped;
    }

    /// <summary>IN 句に渡す collection を、 件数の分かる list にする。 <c>null</c> は空として扱う。</summary>
    public static IReadOnlyList<T> ToList<T>(IEnumerable<T>? values)
        => values as IReadOnlyList<T> ?? values?.ToList() ?? (IReadOnlyList<T>)Array.Empty<T>();

    /// <summary>IN 句に書く parameter 名の並び (<c>@ids_0,@ids_1</c>) を返す。</summary>
    /// <param name="prefix">parameter 名の、 番号の前の部分。</param>
    /// <param name="count">値の数。</param>
    /// <param name="empty">値が無いときに書く SQL。 どの値にも一致しない問い合わせを渡す。</param>
    public static string ListNames(string prefix, int count, string empty = "")
    {
        if (count == 0) return empty;
        var names = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            if (i > 0) names.Append(',');
            names.Append(prefix).Append(i.ToString(CultureInfo.InvariantCulture));
        }
        return names.ToString();
    }

    /// <summary>
    /// 指定した <paramref name="parameterType"/> から「Parent collection 参照を返す accessor」を構築する。
    /// 候補 (順):
    /// <list type="number">
    ///   <item>property <c>Parent</c> (public/internal)</item>
    ///   <item>field <c>_parent</c> (Microsoft.Data.SqlClient.SqlParameter)</item>
    ///   <item>field <c>parent</c></item>
    ///   <item>field <c>m_collRef</c> (Oracle.ManagedDataAccess.Client.OracleParameter)</item>
    /// </list>
    /// 見つからない場合は <c>null</c> を返し、 cache される。
    /// </summary>
    private static Func<DbParameter, object?>? BuildParentAccessor(Type parameterType)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // 1) Property "Parent"
        var prop = parameterType.GetProperty("Parent", flags);
        if (prop != null && prop.CanRead)
        {
            return p => prop.GetValue(p);
        }

        // 2) Field 候補を BaseType まで遡って探す。
        // - "_parent" : Microsoft.Data.SqlClient.SqlParameter / Npgsql 系
        // - "parent"  : 一般慣習
        // - "m_collRef": Oracle.ManagedDataAccess.Client.OracleParameter (m_collRef は
        //   OracleParameterCollection への参照を持つ。 v3.4 hotfix で追加)
        var t = parameterType;
        while (t != null && t != typeof(object))
        {
            var field = t.GetField("_parent", flags)
                        ?? t.GetField("parent", flags)
                        ?? t.GetField("m_collRef", flags);
            if (field != null)
            {
                return p => field.GetValue(p);
            }
            t = t.BaseType;
        }
        return null;
    }
}
