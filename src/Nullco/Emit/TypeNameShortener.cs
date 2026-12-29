using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Nullco.Models;

namespace Nullco.Emit;

/// <summary>
/// 生成したコードの <c>global::</c> 付きの型名を短くし、 必要な <c>using</c> を namespace の中に書く。
/// 短くすると別の型やメンバーを指しうる名前は、 <c>global::</c> のまま残す。
/// </summary>
internal static class TypeNameShortener
{
    private const string GlobalPrefix = "global::";
    /// <summary>Nullco の実行時の library。 中の型は、 すべて短くする対象に含める。</summary>
    private static readonly string[] RuntimeNamespaces = ["Nullco.Abstractions", "Nullco.Transactions"];

    /// <summary>生成コードが使う標準の型。</summary>
    private static readonly Dictionary<string, string[]> KnownTypes = new(StringComparer.Ordinal)
    {
        ["System"] = ["Action", "Convert", "DateOnly", "DateTime", "DateTimeOffset", "DBNull", "Exception", "Func", "Guid", "InvalidOperationException", "NotSupportedException", "TimeOnly", "TimeSpan"],
        ["System.Collections.Generic"] = ["Dictionary", "HashSet", "IAsyncEnumerable", "ICollection", "IDictionary", "IEnumerable", "IList", "IReadOnlyCollection", "IReadOnlyDictionary", "IReadOnlyList", "ISet", "KeyValuePair", "List"],
        ["System.Data"] = ["CommandBehavior", "CommandType", "ConnectionState", "DbType", "IsolationLevel"],
        ["System.Data.Common"] = ["DbConnection", "DbParameter", "DbTransaction"],
        ["System.Globalization"] = ["CultureInfo", "DateTimeStyles", "NumberStyles"],
        ["System.Linq"] = ["Enumerable"],
        ["System.Runtime.CompilerServices"] = ["EnumeratorCancellation"],
        ["System.Text"] = ["StringBuilder"],
        ["System.Threading"] = ["CancellationToken"],
        ["System.Threading.Tasks"] = ["Task", "ValueTask"],
    };

    /// <param name="source"><c>namespace {ns}</c> を 1 つだけ持つ生成コード。</param>
    /// <param name="ns">repository の namespace。</param>
    /// <param name="reserved">短くできない名前。 null なら <paramref name="source"/> をそのまま返す。</param>
    /// <param name="expressionTypes">SQL の中の式が参照する型の完全名。 型名とその後ろの static メンバーの境目を見分けるために使う。</param>
    public static string Shorten(string source, string ns, ReservedNames? reserved, IReadOnlyCollection<string>? expressionTypes = null)
    {
        if (reserved is not { } names || ns.Length == 0)
        {
            return source;
        }
        var members = new HashSet<string>(names.Members, StringComparer.Ordinal);
        var types = new HashSet<string>(names.Types, StringComparer.Ordinal);
        var references = FindReferences(source);
        if (expressionTypes is { Count: > 0 })
        {
            references = references.ConvertAll(r => expressionTypes.Where(t => r.Path.StartsWith(t + ".", StringComparison.Ordinal)).OrderByDescending(static t => t.Length).FirstOrDefault() is { } type
                ? new Reference(r.Start, type, IsGeneric: false)
                : r);
        }

        // 同じ短い名前になる型が 2 つあれば、 標準の型、 同じ namespace の型、 その他の順に 1 つだけ短くする
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var usings = new SortedSet<string>(StringComparer.Ordinal);
        var aliases = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in references.Select(static r => r.Path).Distinct(StringComparer.Ordinal).OrderBy(p => Rank(p, ns)).ThenBy(static p => p, StringComparer.Ordinal))
        {
            var knownNamespace = FindKnownNamespace(path);
            var isOwn = knownNamespace is null && path.StartsWith(ns + ".", StringComparison.Ordinal);
            var shortName = knownNamespace is not null ? path.Substring(knownNamespace.Length + 1)
                : isOwn ? path.Substring(ns.Length + 1)
                : path.Substring(path.LastIndexOf('.') + 1);
            var head = shortName.Split('.')[0];
            var target = path.Substring(0, path.Length - shortName.Length + head.Length);
            if (members.Contains(head)
                || (!isOwn && types.Contains(head))
                || (owners.TryGetValue(head, out var owner) && owner != target))
            {
                continue;
            }
            if (knownNamespace is null && !isOwn)
            {
                // 型引数を持つ型には別名を付けられない
                if (references.Any(r => r.Path == path && r.IsGeneric) || path.IndexOf('.') < 0)
                {
                    continue;
                }
                aliases.Add("using " + shortName + " = " + GlobalPrefix + path + ";");
            }
            else if (knownNamespace is not null)
            {
                usings.Add(knownNamespace);
            }
            owners[head] = target;
            replacements.Add(path, shortName);
        }

        var text = new StringBuilder(source.Length);
        var cursor = 0;
        foreach (var reference in references)
        {
            if (!replacements.TryGetValue(reference.Path, out var shortName))
            {
                continue;
            }
            text.Append(source, cursor, reference.Start - cursor).Append(shortName);
            cursor = reference.Start + GlobalPrefix.Length + reference.Path.Length;
        }
        text.Append(source, cursor, source.Length - cursor);

        var directives = usings.Select(u => "using " + (names.ShadowedRoots.Contains(u.Split('.')[0]) ? GlobalPrefix : string.Empty) + u + ";").Concat(aliases).ToList();
        if (directives.Count == 0)
        {
            return text.ToString();
        }
        var opening = "namespace " + ns + "\n{\n";
        return text.ToString().Replace(opening, opening + string.Concat(directives.Select(static d => "    " + d + "\n")) + "\n");
    }

    private static int Rank(string path, string ns)
        => FindKnownNamespace(path) is not null ? 0 : path.StartsWith(ns + ".", StringComparison.Ordinal) ? 1 : 2;

    private static string? FindKnownNamespace(string path)
    {
        if (RuntimeNamespaces.FirstOrDefault(n => path.StartsWith(n + ".", StringComparison.Ordinal)) is { } runtime)
        {
            return runtime;
        }
        foreach (var pair in KnownTypes)
        {
            if (!path.StartsWith(pair.Key + ".", StringComparison.Ordinal))
            {
                continue;
            }
            var name = path.Substring(pair.Key.Length + 1).Split('.')[0];
            if (pair.Value.Contains(name))
            {
                return pair.Key;
            }
        }
        return null;
    }

    private readonly record struct Reference(int Start, string Path, bool IsGeneric);

    /// <summary><c>global::A.B.C</c> の位置。 文字列と comment の中は対象外。</summary>
    private static List<Reference> FindReferences(string source)
    {
        var references = new List<Reference>();
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '"')
            {
                i = SkipString(source, i);
            }
            else if (c == '\'')
            {
                i++;
                while (source[i] != '\'') i += source[i] == '\\' ? 2 : 1;
                i++;
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                i = source.IndexOf('\n', i);
                if (i < 0) break;
            }
            else if (c == 'g' && string.CompareOrdinal(source, i, GlobalPrefix, 0, GlobalPrefix.Length) == 0)
            {
                var end = i + GlobalPrefix.Length;
                while (end < source.Length && (char.IsLetterOrDigit(source[end]) || source[end] is '_' or '.' or '@')) end++;
                references.Add(new Reference(i, source.Substring(i + GlobalPrefix.Length, end - i - GlobalPrefix.Length), end < source.Length && source[end] == '<'));
                i = end;
            }
            else
            {
                i++;
            }
        }
        return references;
    }

    private static int SkipString(string source, int start)
    {
        var quotes = 0;
        while (start + quotes < source.Length && source[start + quotes] == '"') quotes++;
        if (quotes == 2)
        {
            return start + 2;
        }
        var i = start + quotes;
        if (quotes >= 3)
        {
            var close = source.IndexOf(new string('"', quotes), i, StringComparison.Ordinal);
            return close < 0 ? source.Length : close + quotes;
        }
        var isVerbatim = start > 0 && source[start - 1] == '@';
        for (; i < source.Length; i++)
        {
            if (source[i] == '\\' && !isVerbatim)
            {
                i++;
            }
            else if (source[i] == '"')
            {
                if (isVerbatim && i + 1 < source.Length && source[i + 1] == '"')
                {
                    i++;
                    continue;
                }
                return i + 1;
            }
        }
        return source.Length;
    }
}
