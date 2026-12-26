namespace Nullco.Abstractions;

/// <summary>
/// 集約ルートを変更できる callback の marker。 <see cref="AggregateContext.AddCallback"/> で登録する。
/// 戻り値が以降の処理で使われるため、 immutable な entity では変更後の instance を返す。
/// </summary>
public interface IEntityCallback
{
}

/// <summary>Save の最初に呼ばれる。 アプリ側での ID 採番に使う。</summary>
public interface IBeforeConvertCallback<T> : IEntityCallback
    where T : class
{
    T OnBeforeConvert(T aggregate);
}

public interface IBeforeSaveCallback<T> : IEntityCallback
    where T : class
{
    T OnBeforeSave(T aggregate, bool isNew);
}

public interface IAfterSaveCallback<T> : IEntityCallback
    where T : class
{
    T OnAfterSave(T aggregate);
}

public interface IAfterConvertCallback<T> : IEntityCallback
    where T : class
{
    T OnAfterConvert(T aggregate);
}

/// <summary>集約の instance を渡して削除したときだけ呼ばれる (ID 指定の削除では呼ばれない)。</summary>
public interface IBeforeDeleteCallback<T> : IEntityCallback
    where T : class
{
    T OnBeforeDelete(T aggregate);
}

public interface IAfterDeleteCallback<T> : IEntityCallback
    where T : class
{
    T OnAfterDelete(T aggregate);
}
