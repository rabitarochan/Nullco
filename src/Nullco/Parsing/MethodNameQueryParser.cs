using Nullco.Dialects;
using Nullco.Models;
using Nullco.Naming;
using System;
using System.Collections.Generic;
using System.Text;

namespace Nullco.Parsing;

internal static class MethodNameQueryParser
{
    internal readonly record struct MethodParam(string Name, string TypeFullName);

    internal readonly record struct DerivedParameter(string ParamName, string ColumnName);

    internal readonly record struct DerivedQueryResult(
        string Sql,
        EquatableArray<DerivedParameter> Parameters);

    private enum Conn { And, Or }

    private enum Verb { Find, Count, Delete }

    private readonly record struct Predicate(string PropName, Conn Connector);

    public static DerivedQueryResult? TryParse(
        string methodName,
        IReadOnlyList<MethodParam> parameters,
        EntityShapeModel entity,
        NamingConventionKind namingKind,
        IDialect dialect,
        string entityClassName)
        => TryParse(methodName, parameters, entity, namingKind, dialect, entityClassName, out _, out _);

    /// <summary>
    /// 失敗時の理由 (NULL013 用) と verb の認識可否を返すオーバーロード。
    /// hasRecognizedVerb=false の場合は「derivation 対象外」として silently 扱う。
    /// </summary>
    public static DerivedQueryResult? TryParse(
        string methodName,
        IReadOnlyList<MethodParam> parameters,
        EntityShapeModel entity,
        NamingConventionKind namingKind,
        IDialect dialect,
        string entityClassName,
        out string? failureReason,
        out bool hasRecognizedVerb)
    {
        failureReason = null;
        hasRecognizedVerb = false;

        if (string.IsNullOrEmpty(methodName))
        {
            return null;
        }

        // 文法: Verb "By" Prop ( ("And"|"Or") Prop )* ("OrderBy" Prop ("Asc"|"Desc")?)?
        if (!TryConsumeVerb(methodName, out var verb, out var rest, out var limit))
        {
            return null;
        }
        hasRecognizedVerb = true;

        const string by = "By";
        if (!rest.StartsWith(by, StringComparison.Ordinal))
        {
            failureReason = "expected 'By' after verb";
            return null;
        }
        rest = rest.Substring(by.Length);
        if (rest.Length == 0)
        {
            failureReason = "no predicate property after 'By'";
            return null;
        }

        // 末尾の "OrderBy<Prop>(Asc|Desc)?" を切り出す
        string? orderByClause = null;
        var orderByIdx = rest.IndexOf("OrderBy", StringComparison.Ordinal);
        if (orderByIdx >= 0)
        {
            var orderBySuffix = rest.Substring(orderByIdx + "OrderBy".Length);
            rest = rest.Substring(0, orderByIdx);
            orderByClause = BuildOrderByClause(orderBySuffix, entity);
            if (orderByClause is null)
            {
                failureReason = "OrderBy property '" + orderBySuffix + "' not found on entity '" + entityClassName + "'";
                return null;
            }
        }

        var predicates = SplitPredicates(rest);
        if (predicates is null || predicates.Count == 0)
        {
            failureReason = "no predicates parsed";
            return null;
        }

        var whereSb = new StringBuilder();
        var derived = new List<DerivedParameter>(predicates.Count);
        for (var i = 0; i < predicates.Count; i++)
        {
            var pred = predicates[i];
            var column = FindColumn(entity, pred.PropName);
            if (column is null)
            {
                failureReason = "property '" + pred.PropName + "' not found on entity '" + entityClassName + "'";
                return null;
            }
            var paramName = ToCamel(pred.PropName);
            var matched = MatchParam(parameters, paramName);
            if (matched is null)
            {
                failureReason = "no method parameter matches predicate '" + pred.PropName + "' (expected parameter named '" + paramName + "')";
                return null;
            }
            if (i > 0)
            {
                whereSb.Append(pred.Connector == Conn.And ? " AND " : " OR ");
            }
            whereSb.Append(column.Value.ColumnName);
            whereSb.Append(" = ");
            whereSb.Append(dialect.ParameterPrefix);
            whereSb.Append(matched.Value.Name);
            derived.Add(new DerivedParameter(matched.Value.Name, column.Value.ColumnName));
        }

        var tableName = ResolveTableName(entity, entityClassName, namingKind);
        var baseSql = verb switch
        {
            Verb.Count => "SELECT COUNT(*) FROM " + tableName + " WHERE " + whereSb.ToString(),
            Verb.Delete => "DELETE FROM " + tableName + " WHERE " + whereSb.ToString(),
            _ => "SELECT " + BuildSelectList(entity) + " FROM " + tableName + " WHERE " + whereSb.ToString(),
        };
        if (orderByClause is not null)
        {
            baseSql = baseSql + " ORDER BY " + orderByClause;
        }
        if (limit is int n && verb == Verb.Find)
        {
            baseSql = baseSql + " LIMIT " + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return new DerivedQueryResult(baseSql, new EquatableArray<DerivedParameter>(derived.ToArray()));
    }

    private static string? BuildOrderByClause(string suffix, EntityShapeModel entity)
    {
        if (suffix.Length == 0)
        {
            return null;
        }
        var direction = "ASC";
        if (suffix.EndsWith("Desc", StringComparison.Ordinal))
        {
            direction = "DESC";
            suffix = suffix.Substring(0, suffix.Length - 4);
        }
        else if (suffix.EndsWith("Asc", StringComparison.Ordinal))
        {
            suffix = suffix.Substring(0, suffix.Length - 3);
        }
        if (suffix.Length == 0)
        {
            return null;
        }
        var col = FindColumn(entity, suffix);
        if (col is null)
        {
            return null;
        }
        return col.Value.ColumnName + " " + direction;
    }

    private static bool TryConsumeVerb(string methodName, out Verb verb, out string rest, out int? limit)
    {
        limit = null;
        if (methodName.StartsWith("Find", StringComparison.Ordinal))
        {
            verb = Verb.Find;
            rest = methodName.Substring(4);
            return true;
        }
        // Get は Find と同じ SQL を出す (戻り値が nullable なら null OK、 そうでなければ emitter 側で NULL → 例外)
        if (methodName.StartsWith("Get", StringComparison.Ordinal))
        {
            verb = Verb.Find;
            rest = methodName.Substring(3);
            return true;
        }
        if (methodName.StartsWith("Count", StringComparison.Ordinal))
        {
            verb = Verb.Count;
            rest = methodName.Substring(5);
            return true;
        }
        if (methodName.StartsWith("Delete", StringComparison.Ordinal))
        {
            verb = Verb.Delete;
            rest = methodName.Substring(6);
            return true;
        }
        // Top<N> / First は Find の代替動詞 (LIMIT を伴う)
        if (methodName.StartsWith("Top", StringComparison.Ordinal))
        {
            var i = 3;
            var start = i;
            while (i < methodName.Length && char.IsDigit(methodName[i])) i++;
            if (i > start
                && int.TryParse(
                    methodName.Substring(start, i - start),
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var n))
            {
                limit = n;
                verb = Verb.Find;
                rest = methodName.Substring(i);
                return true;
            }
        }
        if (methodName.StartsWith("First", StringComparison.Ordinal))
        {
            limit = 1;
            verb = Verb.Find;
            rest = methodName.Substring(5);
            return true;
        }
        verb = Verb.Find;
        rest = string.Empty;
        return false;
    }

    /// <summary>
    /// "Status", "StatusAndCategory", "StatusOrCategoryAndOwner" などを
    /// And/Or で切って Predicate 列にする。 切るときは「And/Or の直後がプロパティ候補 (entity 上に存在)」
    /// を貪欲に探す。 プロパティ自身が "And" や "Or" を含む場合は entity 側に長い名前で
    /// 一致する候補を優先採用 (LongestMatchFirst)。
    /// </summary>
    private static List<Predicate>? SplitPredicates(string rest)
    {
        var list = new List<Predicate>();
        var current = new StringBuilder();
        var connector = Conn.And; // 先頭の連結子は使われない
        var i = 0;
        while (i < rest.Length)
        {
            // 区切り候補: "And" / "Or" だが、 大文字始まりで前文字までで current が空ではないこと
            if (current.Length > 0 && IsConnectorAt(rest, i, out var conn, out var advance))
            {
                // 既存 current を Predicate 化
                list.Add(new Predicate(current.ToString(), connector));
                current.Clear();
                connector = conn;
                i += advance;
                continue;
            }
            current.Append(rest[i]);
            i++;
        }
        if (current.Length > 0)
        {
            list.Add(new Predicate(current.ToString(), connector));
        }
        return list;
    }

    private static bool IsConnectorAt(string s, int i, out Conn conn, out int length)
    {
        // "And" or "Or" with next char being upper letter (= 次の Prop の先頭)
        if (i + 3 <= s.Length && s[i] == 'A' && s[i + 1] == 'n' && s[i + 2] == 'd')
        {
            if (i + 3 < s.Length && char.IsUpper(s[i + 3]))
            {
                conn = Conn.And;
                length = 3;
                return true;
            }
        }
        if (i + 2 <= s.Length && s[i] == 'O' && s[i + 1] == 'r')
        {
            if (i + 2 < s.Length && char.IsUpper(s[i + 2]))
            {
                conn = Conn.Or;
                length = 2;
                return true;
            }
        }
        conn = Conn.And;
        length = 0;
        return false;
    }

    private static EntityColumnBinding? FindColumn(EntityShapeModel entity, string propName)
    {
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (string.Equals(entity.Columns[i].MemberName, propName, StringComparison.OrdinalIgnoreCase))
            {
                return entity.Columns[i];
            }
        }
        return null;
    }

    private static MethodParam? MatchParam(IReadOnlyList<MethodParam> parameters, string paramName)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            if (string.Equals(parameters[i].Name, paramName, StringComparison.OrdinalIgnoreCase))
            {
                return parameters[i];
            }
        }
        return null;
    }

    private static string ToCamel(string value)
    {
        if (string.IsNullOrEmpty(value) || !char.IsUpper(value[0]))
        {
            return value;
        }
        return char.ToLowerInvariant(value[0]) + value.Substring(1);
    }

    private static string ResolveTableName(EntityShapeModel entity, string entityClassName, NamingConventionKind namingKind)
    {
        if (!string.IsNullOrEmpty(entity.TableName))
        {
            return entity.TableName!;
        }
        return NamingConvention.Convert(namingKind, entityClassName);
    }

    private static string BuildSelectList(EntityShapeModel entity)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(entity.Columns[i].ColumnName);
        }
        return sb.ToString();
    }
}
