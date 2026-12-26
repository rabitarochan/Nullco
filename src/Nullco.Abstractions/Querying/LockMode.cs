namespace Nullco.Abstractions;

/// <summary>SELECT 時に取得する行ロック。 SQLite は行ロックを持たないため無視される。</summary>
public enum LockMode
{
    None,

    /// <summary>共有ロック (PostgreSQL / MySQL の <c>FOR SHARE</c>)。</summary>
    PessimisticRead,

    /// <summary>排他ロック (<c>FOR UPDATE</c>)。</summary>
    PessimisticWrite,
}
