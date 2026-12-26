using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace Nullco.Abstractions;

/// <summary>生成コード用。 メソッド名からコンパイル時に組み立てた SQL と、 その parameter。</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SqlStatement(string sql)
{
    private enum ValueKind
    {
        Column,
        Text,
        StartsWith,
        EndsWith,
        Contains,
    }

    private readonly List<(string Name, string Path, object Value, ValueKind Kind)> _parameters = new();

    internal string Sql { get; } = sql;

    /// <summary>ページの総件数を数える SQL。</summary>
    public string? CountSql { get; init; }

    /// <summary><c>true</c> なら、 引数で渡された並び順と件数制限を実行時に足す。 <c>false</c> なら SQL は完成している。</summary>
    public bool AcceptsPaging { get; init; }

    /// <summary>
    /// 件数制限と行 lock を同じ SELECT に書けない DB で、 対象の行を選ぶ SELECT。
    /// 指定すると、 並び順と件数制限はこちらに足し、 本体の <c>WHERE ROWID IN</c> に入れる。
    /// </summary>
    public string? RowSelect { get; init; }

    /// <summary>削除する集約の ID を選ぶ SELECT なら <c>true</c>。 <c>false</c> なら SQL は DELETE 文。</summary>
    public bool SelectsIds { get; init; }

    /// <summary>値を <paramref name="path"/> の列に合わせて変換して渡す。</summary>
    public SqlStatement Bind(string name, string path, object? value)
        => Add(name, path, value, ValueKind.Column);

    /// <summary>値が <c>null</c> なら、 SQL は <c>IS NULL</c> になっていて parameter を持たないため、 何も渡さない。</summary>
    public SqlStatement BindUnlessNull(string name, string path, object? value)
        => value is null ? this : Bind(name, path, value);

    /// <summary>IN 句の値を <c>{name}_0</c>、 <c>{name}_1</c> … という名前で渡す。</summary>
    public SqlStatement BindList(string name, string path, IEnumerable values)
    {
        var index = 0;
        foreach (var value in values)
        {
            _parameters.Add((Numbered(name, index++), path, value ?? DBNull.Value, ValueKind.Column));
        }
        return this;
    }

    /// <summary>LIKE のパターンをそのまま渡す。</summary>
    public SqlStatement BindText(string name, string? pattern) => Add(name, string.Empty, pattern, ValueKind.Text);

    /// <summary>前方一致のパターンにして渡す。 値に含まれるワイルドカードは <c>!</c> で escape する。</summary>
    public SqlStatement BindStartsWith(string name, string? value) => Add(name, string.Empty, value, ValueKind.StartsWith);

    public SqlStatement BindEndsWith(string name, string? value) => Add(name, string.Empty, value, ValueKind.EndsWith);

    public SqlStatement BindContains(string name, string? value) => Add(name, string.Empty, value, ValueKind.Contains);

    /// <summary>IN 句に書く parameter 名の並び。 空なら、 どの行にも一致しない <c>NULL</c> を返す。</summary>
    /// <param name="name">parameter 名の共通部分。</param>
    /// <param name="count">値の数。</param>
    /// <param name="ignoreCase"><c>true</c> なら <c>UPPER(...)</c> で囲む。</param>
    public static string ListOf(string name, int count, bool ignoreCase = false)
        => count == 0
            ? "NULL"
            : string.Join(", ", Enumerable.Range(0, count).Select(i => ignoreCase ? "UPPER(" + Numbered(name, i) + ")" : Numbered(name, i)));

    internal static string Numbered(string name, int index) => name + "_" + index.ToString(CultureInfo.InvariantCulture);

    internal void BindTo<T>(SqlText sql, EntityMapping<T> mapping)
        where T : class
    {
        foreach (var (name, path, value, kind) in _parameters)
        {
            if (kind == ValueKind.Column)
            {
                sql.Bind(name, mapping.Resolve(path).Codec, value is DBNull ? null : value);
                continue;
            }
            var text = (string)value;
            sql.Bind(name, ColumnCodec.Text, kind switch
            {
                ValueKind.StartsWith => sql.Dialect.EscapeLike(text) + "%",
                ValueKind.EndsWith => "%" + sql.Dialect.EscapeLike(text),
                ValueKind.Contains => "%" + sql.Dialect.EscapeLike(text) + "%",
                _ => text,
            });
        }
    }

    private SqlStatement Add(string name, string path, object? value, ValueKind kind)
    {
        _parameters.Add((name, path, value ?? throw new ArgumentNullException(name.TrimStart('@', ':'), "The generated condition does not accept null."), kind));
        return this;
    }
}
