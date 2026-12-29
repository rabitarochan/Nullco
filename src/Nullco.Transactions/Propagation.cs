namespace Nullco.Transactions;

/// <summary>既に transaction があるときの振る舞い。 名前と意味は Spring の Propagation に合わせている。</summary>
public enum Propagation
{
    /// <summary>進行中の transaction があれば参加し、 無ければ開始する。</summary>
    Required = 0,

    /// <summary>
    /// 常に新しい transaction を開始する。 進行中の transaction があれば別の connection を使うため、
    /// connection を同時に 2 本使う。
    /// </summary>
    RequiresNew = 1,

#if NET
    /// <summary>
    /// 進行中の transaction があれば savepoint を作り、 失敗したらそこまで戻す。 無ければ開始する。
    /// .NET 8 以降でだけ使える。
    /// </summary>
    Nested = 2,
#endif

    /// <summary>進行中の transaction に参加する。 無ければ例外にする。</summary>
    Mandatory = 3,
}
