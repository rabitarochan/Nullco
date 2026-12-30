using System.Data;
using System.Data.Common;

namespace Nullco.Transactions;

/// <summary>rollback できる範囲 1 つ分の状態。 transaction の開始か savepoint ごとに作り、 内側から外側へつなぐ。</summary>
internal sealed class TransactionFrame(DbConnection connection, DbTransaction transaction, IsolationLevel requestedLevel, TransactionFrame? outer)
{
    public DbConnection Connection { get; } = connection;

    public DbTransaction Transaction { get; } = transaction;

    /// <summary>driver は指定より強い分離レベルに変えることがあるため、 指定された値も残す。</summary>
    public IsolationLevel RequestedLevel { get; } = requestedLevel;

    public TransactionFrame? Outer { get; } = outer;

    /// <summary>null なら transaction そのもの。</summary>
    public string? Savepoint { get; init; }

    /// <summary>この transaction のためだけに作った connection。 終わったら dispose する。</summary>
    public bool OwnsConnection { get; init; }

    /// <summary>この transaction のために開いた connection。 終わったら閉じて pool に返す。</summary>
    public bool OpenedConnection { get; init; }

    public bool IsRollbackOnly { get; set; }

    public bool IsEnded { get; set; }

    /// <summary>まだ終わっていない参加者の数。</summary>
    public int Participants { get; set; }
}
