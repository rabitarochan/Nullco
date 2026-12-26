using System;

namespace Nullco.Abstractions;

/// <summary>
/// 監査・callback・event の設定。 repository に <see cref="AggregateContext"/> 型の field / property があれば
/// 生成コードがそれを使い、 無ければ <see cref="Default"/> を使う。 登録は起動時に済ませておく想定だが、 実行中の追加も安全。
/// </summary>
public sealed class AggregateContext
{
    private readonly object _gate = new();
    private volatile IEntityCallback[] _callbacks = Array.Empty<IEntityCallback>();

    public static AggregateContext Default { get; } = new();

    /// <summary>監査日時の時計。 既定は <see cref="DateTimeOffset.UtcNow"/>。</summary>
    public Func<DateTimeOffset> Clock { get; set; } = static () => DateTimeOffset.UtcNow;

    /// <summary>監査ユーザー。 Spring Data の <c>AuditorAware</c> に相当する。 <c>null</c> を返すとユーザー列は変更しない。</summary>
    public Func<object?>? CurrentAuditor { get; set; }

    /// <summary>集約ルートの lifecycle event。 handler の例外は Save / Delete を失敗させる。</summary>
    public event Action<AggregateEvent>? EventPublished;

    /// <summary><see cref="IHasDomainEvents"/> の domain event。</summary>
    public event Action<object>? DomainEventPublished;

    /// <summary>callback を登録順に呼び出す。</summary>
    public AggregateContext AddCallback(IEntityCallback callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        lock (_gate)
        {
            var next = new IEntityCallback[_callbacks.Length + 1];
            _callbacks.CopyTo(next, 0);
            next[_callbacks.Length] = callback;
            _callbacks = next;
        }
        return this;
    }

    internal bool HasEventListeners => EventPublished is not null;

    internal IEntityCallback[] Callbacks => _callbacks;

    internal void Publish(AggregateEvent aggregateEvent) => EventPublished?.Invoke(aggregateEvent);

    internal void PublishDomainEvents(object aggregate)
    {
        if (aggregate is not IHasDomainEvents { DomainEvents.Count: > 0 } source)
        {
            return;
        }
        var events = new object[source.DomainEvents.Count];
        var i = 0;
        foreach (var domainEvent in source.DomainEvents)
        {
            events[i++] = domainEvent;
        }
        source.ClearDomainEvents();
        foreach (var domainEvent in events)
        {
            DomainEventPublished?.Invoke(domainEvent);
        }
    }
}
