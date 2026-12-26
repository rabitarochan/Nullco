namespace Nullco.Abstractions;

/// <summary>集約ルートの lifecycle event の基底型。 <see cref="AggregateContext.EventPublished"/> で購読する。</summary>
public abstract record AggregateEvent(object? Entity, object? Id);

/// <summary>Save の最初 (監査列の設定後、 SQL 組み立て前)。</summary>
public sealed record BeforeConvertEvent<T>(T Aggregate, object? Id) : AggregateEvent(Aggregate, Id)
    where T : class;

/// <summary>INSERT / UPDATE の直前。</summary>
public sealed record BeforeSaveEvent<T>(T Aggregate, object? Id, bool IsNew) : AggregateEvent(Aggregate, Id)
    where T : class;

/// <summary>集約全体の書き込み後。 transaction の commit 前に流れる。</summary>
public sealed record AfterSaveEvent<T>(T Aggregate, object? Id, bool IsNew) : AggregateEvent(Aggregate, Id)
    where T : class;

/// <summary>DELETE の直前。 ID 指定の削除では <c>Aggregate</c> が <c>null</c> になる。</summary>
public sealed record BeforeDeleteEvent<T>(T? Aggregate, object? Id) : AggregateEvent(Aggregate, Id)
    where T : class;

public sealed record AfterDeleteEvent<T>(T? Aggregate, object? Id) : AggregateEvent(Aggregate, Id)
    where T : class;

/// <summary>DB から集約全体を読み込んだ後。</summary>
public sealed record AfterConvertEvent<T>(T Aggregate, object? Id) : AggregateEvent(Aggregate, Id)
    where T : class;
