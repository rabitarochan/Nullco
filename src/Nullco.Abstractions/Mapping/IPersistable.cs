using System.Collections.Generic;

namespace Nullco.Abstractions;

/// <summary>新規かどうかを entity 自身が判定する場合に実装する。 ID をアプリ側で採番する entity で使う。</summary>
public interface IPersistable
{
    bool IsNew { get; }
}

/// <summary>集約ルートが溜めた domain event。 Save / Delete の後に <see cref="AggregateContext.DomainEventPublished"/> へ流れる。</summary>
public interface IHasDomainEvents
{
    IReadOnlyCollection<object> DomainEvents { get; }

    void ClearDomainEvents();
}
