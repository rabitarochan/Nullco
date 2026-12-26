using System.ComponentModel;

namespace Nullco.Abstractions;

/// <summary>検索条件・ソート・件数・ロックをまとめた immutable な query。 Spring Data Relational の <c>Query</c> に相当する。</summary>
public sealed record AggregateQuery
{
    public static AggregateQuery All { get; } = new();

    public Criteria? Criteria { get; init; }

    public Sort Sort { get; init; } = Sort.Unsorted;

    public int? Limit { get; init; }

    public long Offset { get; init; }

    public bool Distinct { get; init; }

    public LockMode Lock { get; init; }

    /// <summary>生成コード用。 指定すると、 <see cref="Criteria"/> の代わりにこの SQL を実行する。</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public SqlStatement? Statement { get; init; }

    public static AggregateQuery Where(Criteria criteria) => new() { Criteria = criteria };

    /// <summary>既存のソートの後ろにキーを追加する。</summary>
    public AggregateQuery OrderBy(Sort sort) => this with { Sort = Sort.And(sort) };

    public AggregateQuery Take(int limit) => this with { Limit = limit };

    public AggregateQuery Skip(long offset) => this with { Offset = offset };

    public AggregateQuery WithLock(LockMode mode) => this with { Lock = mode };
}
