using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Nullco.Emit;
using Nullco.Models;
using Nullco.Naming;

namespace Nullco.Aggregates;

/// <summary>
/// 集約の SQL に書く識別子。 独自の命名規則が返す名前はコンパイル時に分からないため、 目印になる文字で SQL に埋め込み、
/// <see cref="ToParts"/> で C# の式に戻す。 SQL を組み立てる側は、 どちらの場合も普通の文字列として扱える。
/// </summary>
internal sealed class SqlNames(RelationalDialect dialect, NullcoBuildOptions options)
{
    /// <summary>SQL をまとめた生成 class の名前。 命名規則の helper もここに置く。</summary>
    public const string SqlClass = "__NullcoSql";

    // 私用領域の文字。 1 文字が 1 つの式に対応する
    private const char FirstToken = '\uE000';
    private const char LastToken = '\uF8FF';

    private readonly List<SqlPart> _expressions = new();

    public RelationalDialect Dialect { get; } = dialect;

    /// <summary>quote 前の列名またはテーブル名。</summary>
    public string Raw(string clrName, string? explicitName, string prefix = "")
    {
        if (explicitName is not null)
        {
            return prefix + explicitName;
        }
        return prefix + (options.IsCustomNamingConvention
            ? Embed(new SqlPart("Convert(" + AggregateSymbols.Literal(clrName) + ")", IsExpression: true, IsStatic: true))
            : NamingConvention.Convert(options.NamingConventionKind, clrName));
    }

    /// <summary>key 列の既定名に付ける接尾辞。</summary>
    public string KeySuffix => options.IsCustomNamingConvention ? "_key" : options.NamingConventionKind switch
    {
        NamingConventionKind.UpperSnakeCase => "_KEY",
        NamingConventionKind.SnakeCase => "_key",
        _ => "Key",
    };

    public string Quote(string raw)
    {
        if (!raw.Any(IsToken))
        {
            return Dialect.Quote(raw);
        }
        var parts = ToParts(raw);
        var expression = parts.Count == 1
            ? SqlClass + "." + parts[0].Value.Replace("Convert(", "Name(")
            : SqlClass + ".Quote(" + ToExpression(raw) + ")";
        return Embed(new SqlPart(expression, IsExpression: true, IsStatic: true));
    }

    public string QuoteTable(string? schema, string raw)
        => string.IsNullOrEmpty(schema) ? Quote(raw) : Dialect.Quote(schema!) + "." + Quote(raw);

    /// <summary>実行時に決まる部分 (IN 句の parameter 名の並びなど) を SQL に埋め込む。</summary>
    public string Embed(string expression) => Embed(SqlPart.Expression(expression));

    /// <summary>quote 前の名前を返す C# の式。</summary>
    public string ToExpression(string raw)
        => string.Join(" + ", ToParts(raw).Select(static p => p.IsExpression ? SqlClass + "." + p.Value : AggregateSymbols.Literal(p.Value)));

    public bool IsConstant(string sql) => !sql.Any(IsToken);

    /// <summary>名前の変換だけを含む SQL か。 引数に依存しないため、 1 度だけ組み立てればよい。</summary>
    public bool IsStatic(string sql) => ToParts(sql).All(static p => !p.IsExpression || p.IsStatic);

    public List<SqlPart> ToParts(string sql)
    {
        var parts = new List<SqlPart>();
        var start = 0;
        for (var i = 0; i < sql.Length; i++)
        {
            if (!IsToken(sql[i]))
            {
                continue;
            }
            if (i > start) parts.Add(SqlPart.Text(sql.Substring(start, i - start)));
            parts.Add(_expressions[sql[i] - FirstToken]);
            start = i + 1;
        }
        if (start < sql.Length || parts.Count == 0) parts.Add(SqlPart.Text(sql.Substring(start)));
        return parts;
    }

    private string Embed(SqlPart expression)
    {
        var index = _expressions.IndexOf(expression);
        if (index < 0)
        {
            index = _expressions.Count;
            if (index > LastToken - FirstToken)
            {
                throw new NotSupportedException("The aggregate has too many names to convert.");
            }
            _expressions.Add(expression);
        }
        return ((char)(FirstToken + index)).ToString(CultureInfo.InvariantCulture);
    }

    private bool IsToken(char c) => c >= FirstToken && c < FirstToken + _expressions.Count;
}

/// <summary>1 つの SQL 文の中で重ならない parameter 名を付ける。</summary>
internal sealed class ParameterNames(RelationalDialect dialect)
{
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

    // Oracle は :date や :comment のような予約語を parameter 名に使えない
    private readonly string _prefix = dialect.ParameterPrefix + (dialect.SystemName == "oracle" ? "p_" : string.Empty);

    public string Add(string name)
    {
        // ASCII 以外の文字を受け付けない driver があるため、 番号にする
        var isPlain = name.All(static c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_');
        var candidate = _prefix + (isPlain ? name : "p" + Number(_used.Count));
        for (var i = 2; !_used.Add(candidate); i++)
        {
            candidate = _prefix + (isPlain ? name : "p") + "x" + Number(i);
        }
        return candidate;
    }

    /// <summary><c>Key.Warehouse</c> を <c>keyWarehouse</c> にする。</summary>
    public static string FromPath(string path)
    {
        var name = path.Replace(".", string.Empty);
        var upper = name.TakeWhile(char.IsUpper).Count();
        // 頭字語 (URLPath) は、 次の語の先頭を残して小文字にする
        var lowered = upper > 1 && upper < name.Length ? upper - 1 : upper;
        return name.Substring(0, lowered).ToLowerInvariant() + name.Substring(lowered);
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
