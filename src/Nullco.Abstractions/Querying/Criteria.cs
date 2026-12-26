using System;
using System.Collections;
using System.Collections.Generic;

namespace Nullco.Abstractions;

internal enum CriteriaOperator
{
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
    Between,
    NotBetween,
    In,
    NotIn,
    Like,
    NotLike,
    StartsWith,
    EndsWith,
    Contains,
    NotContains,
    IsNull,
    IsNotNull,
}

/// <summary>
/// immutable な検索条件。 列名ではなく CLR プロパティ名で指定する (埋め込みは <c>Address.City</c>)。
/// <c>And</c> / <c>Or</c> は左から順に結合し、 優先順位は括弧として SQL に反映される。
/// 例: <c>Criteria.Where("Status").Is("open").And("Total").GreaterThan(100m)</c>
/// </summary>
public abstract class Criteria
{
    private protected Criteria()
    {
    }

    public static CriteriaStep Where(string property) => new(property, null, isAnd: true);

    public CriteriaStep And(string property) => new(property, this, isAnd: true);

    public CriteriaStep Or(string property) => new(property, this, isAnd: false);

    public Criteria And(Criteria other) => new CompositeCriteria(this, other, isAnd: true);

    public Criteria Or(Criteria other) => new CompositeCriteria(this, other, isAnd: false);

    public Criteria Not() => new NotCriteria(this);
}

/// <summary><see cref="Criteria.Where"/> の続き。 比較演算子を 1 つ選ぶと <see cref="Criteria"/> になる。</summary>
public readonly struct CriteriaStep
{
    private readonly string _property;
    private readonly Criteria? _left;
    private readonly bool _isAnd;
    private readonly bool _ignoreCase;

    internal CriteriaStep(string property, Criteria? left, bool isAnd, bool ignoreCase = false)
    {
        _property = property ?? throw new ArgumentNullException(nameof(property));
        _left = left;
        _isAnd = isAnd;
        _ignoreCase = ignoreCase;
    }

    /// <summary>大文字小文字を区別しない比較にする。 文字列列でのみ有効。</summary>
    public CriteriaStep IgnoreCase() => new(_property, _left, _isAnd, ignoreCase: true);

    /// <summary>等価。 <c>null</c> は <c>IS NULL</c> になる。</summary>
    public Criteria Is(object? value)
        => value is null ? IsNull() : Build(CriteriaOperator.Equal, value);

    /// <summary>非等価。 <c>null</c> は <c>IS NOT NULL</c> になる。</summary>
    public Criteria IsNot(object? value)
        => value is null ? IsNotNull() : Build(CriteriaOperator.NotEqual, value);

    public Criteria LessThan(object value) => Build(CriteriaOperator.LessThan, value);

    public Criteria LessThanOrEqual(object value) => Build(CriteriaOperator.LessThanOrEqual, value);

    public Criteria GreaterThan(object value) => Build(CriteriaOperator.GreaterThan, value);

    public Criteria GreaterThanOrEqual(object value) => Build(CriteriaOperator.GreaterThanOrEqual, value);

    public Criteria Between(object low, object high) => Build(CriteriaOperator.Between, low, high);

    public Criteria NotBetween(object low, object high) => Build(CriteriaOperator.NotBetween, low, high);

    /// <summary>空の集合を渡すと常に偽になる。</summary>
    public Criteria In(IEnumerable values) => Build(CriteriaOperator.In, ToArray(values));

    /// <summary>空の集合を渡すと常に真になる。</summary>
    public Criteria NotIn(IEnumerable values) => Build(CriteriaOperator.NotIn, ToArray(values));

    /// <summary>LIKE。 ワイルドカードは呼び出し側が書く。</summary>
    public Criteria Like(string pattern) => Build(CriteriaOperator.Like, pattern);

    public Criteria NotLike(string pattern) => Build(CriteriaOperator.NotLike, pattern);

    /// <summary>前方一致。 値に含まれる <c>%</c> と <c>_</c> は文字として扱う。</summary>
    public Criteria StartsWith(string value) => Build(CriteriaOperator.StartsWith, value);

    public Criteria EndsWith(string value) => Build(CriteriaOperator.EndsWith, value);

    public Criteria Contains(string value) => Build(CriteriaOperator.Contains, value);

    public Criteria NotContains(string value) => Build(CriteriaOperator.NotContains, value);

    public Criteria IsNull() => Build(CriteriaOperator.IsNull);

    public Criteria IsNotNull() => Build(CriteriaOperator.IsNotNull);

    public Criteria IsTrue() => Build(CriteriaOperator.Equal, true);

    public Criteria IsFalse() => Build(CriteriaOperator.Equal, false);

    private Criteria Build(CriteriaOperator op, params object?[] values)
    {
        if (op is not (CriteriaOperator.In or CriteriaOperator.NotIn))
        {
            foreach (var value in values)
            {
                if (value is null)
                {
                    throw new ArgumentNullException(nameof(values), $"Criteria on '{_property}' does not accept null for {op}. Use IsNull() or IsNotNull().");
                }
            }
        }
        var comparison = new ComparisonCriteria(_property, op, values, _ignoreCase);
        return _left is null ? comparison : new CompositeCriteria(_left, comparison, _isAnd);
    }

    private static object?[] ToArray(IEnumerable values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        var list = new List<object?>();
        foreach (var value in values)
        {
            list.Add(value);
        }
        return list.ToArray();
    }
}

internal sealed class ComparisonCriteria(string property, CriteriaOperator op, object?[] values, bool ignoreCase) : Criteria
{
    public string Property { get; } = property;

    public CriteriaOperator Operator { get; } = op;

    public object?[] Values { get; } = values;

    public bool IgnoreCase { get; } = ignoreCase;
}

internal sealed class CompositeCriteria(Criteria left, Criteria right, bool isAnd) : Criteria
{
    public Criteria Left { get; } = left;

    public Criteria Right { get; } = right;

    public bool IsAnd { get; } = isAnd;
}

internal sealed class NotCriteria(Criteria inner) : Criteria
{
    public Criteria Inner { get; } = inner;
}
