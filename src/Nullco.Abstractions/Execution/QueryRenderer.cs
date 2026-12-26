using System;
using System.Collections.Generic;
using System.Linq;

namespace Nullco.Abstractions;

/// <summary><see cref="AggregateQuery"/> を SQL の WHERE / ORDER BY / 件数制限に変換する。</summary>
internal static class QueryRenderer
{
    /// <summary>生成された <c>SELECT ... FROM table</c> の後ろに、 条件、 並び順、 件数制限、 lock を足す。</summary>
    public static void AppendSelect<T>(SqlText sql, EntityMapping<T> mapping, RootSql root, string select, AggregateQuery query)
        where T : class
    {
        var dialect = sql.Dialect;
        sql.Append(select).Append(dialect.LockTableHint(query.Lock));
        if (query.Lock != LockMode.None && (query.Limit is not null || query.Offset > 0) && !dialect.SupportsLockWithPaging)
        {
            sql.Append(" WHERE ROWID IN (");
            AppendSelect(sql, mapping, root, "SELECT ROWID FROM " + root.Table, query with { Lock = LockMode.None });
            sql.Append(")");
            AppendOrderBy(sql, mapping, query.Sort);
            sql.Append(dialect.LockSuffix(query.Lock));
            return;
        }
        AppendWhere(sql, mapping, query.Criteria);
        AppendOrderBy(sql, mapping, query.Sort);
        dialect.AppendPaging(sql.Builder, query.Limit, query.Offset, query.Sort.IsSorted);
        sql.Append(dialect.LockSuffix(query.Lock));
    }

    /// <summary>メソッド名からコンパイル時に組み立てた SQL。 引数で決まる並び順と件数制限だけを足す。</summary>
    public static void AppendStatement<T>(SqlText sql, EntityMapping<T> mapping, AggregateQuery query)
        where T : class
    {
        var statement = query.Statement!;
        sql.Append(statement.Sql);
        statement.BindTo(sql, mapping);
        if (!statement.AcceptsPaging)
        {
            return;
        }
        if (statement.RowSelect is { } rows)
        {
            sql.Append(" WHERE ROWID IN (").Append(rows);
            AppendOrderBy(sql, mapping, query.Sort);
            sql.Dialect.AppendPaging(sql.Builder, query.Limit, query.Offset, query.Sort.IsSorted);
            sql.Append(")");
            AppendOrderBy(sql, mapping, query.Sort);
        }
        else
        {
            AppendOrderBy(sql, mapping, query.Sort);
            sql.Dialect.AppendPaging(sql.Builder, query.Limit, query.Offset, query.Sort.IsSorted);
        }
        sql.Append(sql.Dialect.LockSuffix(query.Lock));
    }

    public static void AppendCount<T>(SqlText sql, EntityMapping<T> mapping, RootSql root, AggregateQuery query)
        where T : class
    {
        if (query.Statement is { } statement)
        {
            sql.Append(statement.CountSql ?? statement.Sql);
            statement.BindTo(sql, mapping);
            return;
        }
        sql.Append(root.Count);
        AppendWhere(sql, mapping, query.Criteria);
    }

    public static void CheckDistinct(IReadOnlyList<string> paths, AggregateQuery query)
    {
        if (query.Lock != LockMode.None)
        {
            throw new NullcoDataException("Distinct cannot be combined with a row lock.");
        }
        foreach (var order in query.Sort.Orders)
        {
            if (!paths.Contains(order.Property))
            {
                throw new NullcoDataException($"A distinct query can sort only by the columns it returns, but '{order.Property}' is not one of them.");
            }
        }
    }

    /// <summary>
    /// 重複を除いた一部の列を読む。 SELECT DISTINCT は ORDER BY に書ける式を制限するため、 並べ替えと件数制限は外側で行う。
    /// </summary>
    public static void AppendDistinctSelect<T>(SqlText sql, EntityMapping<T> mapping, RootSql root, string selectList, AggregateQuery query)
        where T : class
    {
        sql.Append("SELECT ").Append(selectList).Append(" FROM ");
        AppendDistinctRows(sql, mapping, root, selectList, query.Criteria);
        AppendOrderBy(sql, mapping, query.Sort);
        sql.Dialect.AppendPaging(sql.Builder, query.Limit, query.Offset, query.Sort.IsSorted);
    }

    /// <summary>重複を除いた行の derived table。 Oracle は別名の前の AS を受け付けない。</summary>
    public static void AppendDistinctRows<T>(SqlText sql, EntityMapping<T> mapping, RootSql root, string selectList, Criteria? criteria)
        where T : class
    {
        sql.Append("(SELECT DISTINCT ").Append(selectList).Append(" FROM ").Append(root.Table);
        AppendWhere(sql, mapping, criteria);
        sql.Append(") nullco_distinct");
    }

    public static void AppendWhere<T>(SqlText sql, EntityMapping<T> mapping, Criteria? criteria)
        where T : class
    {
        if (criteria is null)
        {
            return;
        }
        sql.Append(" WHERE ");
        AppendCriteria(sql, mapping, criteria);
    }

    private static void AppendOrderBy<T>(SqlText sql, EntityMapping<T> mapping, Sort sort)
        where T : class
    {
        // 同じ式の 2 回目以降は並び順に影響せず、 SQL Server では構文エラーになる
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var order in sort.Orders)
        {
            var column = sql.Dialect.Quote(mapping.Resolve(order.Property).Name);
            var value = order.IgnoreCase ? "UPPER(" + column + ")" : column;
            if (!seen.Add(value))
            {
                continue;
            }
            sql.Append(seen.Count == 1 ? " ORDER BY " : ", ");
            if (order.NullHandling != NullHandling.Native)
            {
                // NULLS FIRST / LAST は MySQL と SQL Server に無いため、 全 dialect で通る式にする
                sql.Append("CASE WHEN ").Append(column)
                    .Append(order.NullHandling == NullHandling.NullsFirst ? " IS NULL THEN 0 ELSE 1 END, " : " IS NULL THEN 1 ELSE 0 END, ");
            }
            sql.Append(value).Append(order.Direction == SortDirection.Descending ? " DESC" : " ASC");
        }
    }

    private static void AppendCriteria<T>(SqlText sql, EntityMapping<T> mapping, Criteria criteria)
        where T : class
    {
        switch (criteria)
        {
            case CompositeCriteria composite:
                AppendOperand(sql, mapping, composite.Left, composite.IsAnd);
                sql.Append(composite.IsAnd ? " AND " : " OR ");
                AppendOperand(sql, mapping, composite.Right, composite.IsAnd);
                break;
            case NotCriteria not:
                sql.Append("NOT (");
                AppendCriteria(sql, mapping, not.Inner);
                sql.Append(")");
                break;
            case ComparisonCriteria comparison:
                AppendComparison(sql, mapping.Resolve(comparison.Property), comparison);
                break;
        }
    }

    private static void AppendOperand<T>(SqlText sql, EntityMapping<T> mapping, Criteria operand, bool parentIsAnd)
        where T : class
    {
        var needsParentheses = operand is CompositeCriteria composite && composite.IsAnd != parentIsAnd;
        if (needsParentheses) sql.Append("(");
        AppendCriteria(sql, mapping, operand);
        if (needsParentheses) sql.Append(")");
    }

    private static void AppendComparison<T>(SqlText sql, ColumnMapping<T> column, ComparisonCriteria comparison)
    {
        var ignoreCase = comparison.IgnoreCase;
        if (ignoreCase && column.Codec.ClrType != typeof(string))
        {
            throw new NullcoDataException($"IgnoreCase requires a string property, but '{typeof(T).Name}.{column.Path}' is '{column.Codec.ClrType.Name}'.");
        }
        var name = sql.Dialect.Quote(column.Name);
        var left = ignoreCase ? "UPPER(" + name + ")" : name;
        var values = comparison.Values;
        switch (comparison.Operator)
        {
            case CriteriaOperator.IsNull:
                sql.Append(name).Append(" IS NULL");
                return;
            case CriteriaOperator.IsNotNull:
                sql.Append(name).Append(" IS NOT NULL");
                return;
            case CriteriaOperator.In:
            case CriteriaOperator.NotIn:
                AppendIn(sql, column, left, comparison);
                return;
            case CriteriaOperator.Between:
            case CriteriaOperator.NotBetween:
                sql.Append(left).Append(comparison.Operator == CriteriaOperator.Between ? " BETWEEN " : " NOT BETWEEN ");
                AppendValue(sql, column.Codec, values[0], ignoreCase);
                sql.Append(" AND ");
                AppendValue(sql, column.Codec, values[1], ignoreCase);
                return;
            case CriteriaOperator.Like:
            case CriteriaOperator.NotLike:
                sql.Append(left).Append(comparison.Operator == CriteriaOperator.Like ? " LIKE " : " NOT LIKE ");
                AppendValue(sql, ColumnCodec.Text, values[0], ignoreCase);
                return;
            case CriteriaOperator.StartsWith:
            case CriteriaOperator.EndsWith:
            case CriteriaOperator.Contains:
            case CriteriaOperator.NotContains:
                var text = sql.Dialect.EscapeLike((string)values[0]!);
                var pattern = comparison.Operator switch
                {
                    CriteriaOperator.StartsWith => text + "%",
                    CriteriaOperator.EndsWith => "%" + text,
                    _ => "%" + text + "%",
                };
                sql.Append(left).Append(comparison.Operator == CriteriaOperator.NotContains ? " NOT LIKE " : " LIKE ");
                AppendValue(sql, ColumnCodec.Text, pattern, ignoreCase);
                sql.Append(" ESCAPE '!'");
                return;
            default:
                sql.Append(left).Append(comparison.Operator switch
                {
                    CriteriaOperator.Equal => " = ",
                    CriteriaOperator.NotEqual => " <> ",
                    CriteriaOperator.LessThan => " < ",
                    CriteriaOperator.LessThanOrEqual => " <= ",
                    CriteriaOperator.GreaterThan => " > ",
                    CriteriaOperator.GreaterThanOrEqual => " >= ",
                    _ => throw new ArgumentOutOfRangeException(nameof(comparison)),
                });
                AppendValue(sql, column.Codec, values[0], ignoreCase);
                return;
        }
    }

    private static void AppendIn<T>(SqlText sql, ColumnMapping<T> column, string left, ComparisonCriteria comparison)
    {
        var isIn = comparison.Operator == CriteriaOperator.In;
        if (comparison.Values.Length == 0)
        {
            sql.Append(isIn ? "1 = 0" : "1 = 1");
            return;
        }
        sql.Append(left).Append(isIn ? " IN (" : " NOT IN (");
        for (var i = 0; i < comparison.Values.Length; i++)
        {
            if (i > 0) sql.Append(", ");
            AppendValue(sql, column.Codec, comparison.Values[i], comparison.IgnoreCase);
        }
        sql.Append(")");
    }

    private static void AppendValue(SqlText sql, ColumnCodec codec, object? value, bool ignoreCase)
    {
        if (ignoreCase) sql.Append("UPPER(");
        sql.AppendParameter(codec, value);
        if (ignoreCase) sql.Append(")");
    }

    /// <summary>Query by Example を <see cref="Criteria"/> に変換する。 条件が 1 つも無ければ <c>null</c>。</summary>
    public static Criteria? FromExample<T>(EntityMapping<T> mapping, Example<T> example)
        where T : class
    {
        var matcher = example.Matcher;
        Criteria? result = null;
        foreach (var column in mapping.Columns)
        {
            if (matcher.IgnoredPaths.Contains(column.Path))
            {
                continue;
            }
            var value = column.Get(example.Probe);
            var isKey = column.Is(ColumnRole.Id) || column.Is(ColumnRole.Version);
            if (isKey && EntityMapping<T>.IsUnset(value))
            {
                continue;
            }
            if (value is null && !matcher.IncludeNullValues)
            {
                continue;
            }
            if (value is not null && matcher.IgnoreDefaultValues && IsDefault(value))
            {
                continue;
            }
            var condition = ToCriteria(column, value, matcher);
            result = result is null ? condition : matcher.MatchAny ? result.Or(condition) : result.And(condition);
        }
        return result;
    }

    private static Criteria ToCriteria<T>(ColumnMapping<T> column, object? value, ExampleMatcher matcher)
    {
        var step = Criteria.Where(column.Path);
        if (value is not string text)
        {
            return step.Is(value);
        }
        if (matcher.IgnoreCase)
        {
            step = step.IgnoreCase();
        }
        return matcher.StringMatch switch
        {
            StringMatchMode.StartsWith => step.StartsWith(text),
            StringMatchMode.EndsWith => step.EndsWith(text),
            StringMatchMode.Contains => step.Contains(text),
            _ => step.Is(text),
        };
    }

    private static bool IsDefault(object value) => value switch
    {
        bool v => !v,
        DateTime v => v == default,
        DateTimeOffset v => v == default,
        TimeSpan v => v == default,
        double v => v == 0,
        float v => v == 0,
        char v => v == '\0',
        Enum v => Convert.ToDecimal(v, System.Globalization.CultureInfo.InvariantCulture) == 0,
        _ => EntityMapping<object>.IsUnset(value),
    };
}
