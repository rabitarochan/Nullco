using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Nullco.Abstractions;

/// <summary>ORDER BY に埋め込まれる文字列の検査。 build 時の analyzer と実行時の警告で同じ規則を使うため、 source を共有する。</summary>
internal static class OrderByText
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private const string Name = "(?:\"[^\"]+\"|`[^`]+`|\\[[^\\]]+\\]|[\\p{L}_][\\w$#]*)";

    private static readonly Regex Item = new(
        "^\\s*(?:(?<ordinal>\\d+)|(?:" + Name + "\\s*\\.\\s*)*(?<name>" + Name + "))(?:\\s+(?:ASC|DESC))?(?:\\s+NULLS\\s+(?:FIRST|LAST))?\\s*$", Options);

    private static readonly Regex OrderByTail = new("\\bORDER\\s+BY\\b(?<list>[^()]*)$", Options);
    private static readonly Regex NextClause = new("\\b(?:LIMIT|OFFSET|FETCH|FOR|UNION|SELECT)\\b", Options);
    private static readonly Regex NotAName = new("'(?:[^']|'')*'|\\{@\\w+\\}|[@:]\\w+", Options);
    private static readonly Regex AnyName = new("[\\p{L}_][\\w$#]*", Options);
    private static readonly Regex Join = new("\\bJOIN\\b", Options);

    /// <summary><paramref name="position"/> の placeholder が ORDER BY の列を表すか。 <c>{@column} {@direction}</c> の 2 つ目は対象外。</summary>
    public static bool IsColumnPosition(string sql, int position)
    {
        var tail = OrderByTail.Match(sql.Substring(0, position));
        if (!tail.Success)
        {
            return false;
        }
        var list = tail.Groups["list"].Value;
        var before = list.TrimEnd();
        return !NextClause.IsMatch(list) && (before.Length == 0 || before[before.Length - 1] == ',');
    }

    /// <summary>SQL 自体に現れる名前。 別名や JOIN 先の列など、 entity に無くても並べ替えに使える列を含む。</summary>
    public static IEnumerable<string> NamesIn(string sql)
    {
        foreach (Match match in AnyName.Matches(NotAName.Replace(sql, " ")))
        {
            yield return match.Value;
        }
    }

    /// <summary><c>*</c> と JOIN を併用した SQL では、 選択される列がわからない。</summary>
    public static bool HasUnknownColumns(string sql) => sql.IndexOf('*') >= 0 && Join.IsMatch(sql);

    /// <summary>
    /// <paramref name="known"/> に無い列名を返す。 列名の並びとして読めない要素 (式など) は <paramref name="unreadable"/> に入る。
    /// </summary>
    public static List<string> FindUnknown(string orderBy, ICollection<string> known, out List<string> unreadable)
    {
        var unknown = new List<string>();
        unreadable = new List<string>();
        foreach (var part in orderBy.Split(','))
        {
            var match = Item.Match(part);
            if (!match.Success)
            {
                unreadable.Add(part.Trim());
                continue;
            }
            if (match.Groups["ordinal"].Success)
            {
                continue;
            }
            var name = match.Groups["name"].Value;
            if (name[0] is '"' or '`' or '[')
            {
                name = name.Substring(1, name.Length - 2);
            }
            if (!known.Contains(name))
            {
                unknown.Add(name);
            }
        }
        return unknown;
    }
}
