using System.Data;
using System.Data.Common;

namespace Nullco.Transactions;

/// <summary><see cref="TransactionalDbConnection"/> の BeginTransaction が返す transaction。 参加しただけなら、 commit しても外側は確定しない。</summary>
internal sealed class TransactionalDbTransaction(TransactionalDbConnection connection, DbTransactionScope scope) : DbTransaction
{
    public bool IsCompleted => scope.IsCompleted;

    public override IsolationLevel IsolationLevel => scope.Frame.Transaction.IsolationLevel;

    /// <summary>ADO.NET の決まりに合わせ、 完了後は null にする。</summary>
    protected override DbConnection? DbConnection => IsCompleted ? null : connection;

    public override void Commit() => scope.Commit();

    public override void Rollback() => scope.Dispose();

#if NET
    public override System.Threading.Tasks.Task CommitAsync(System.Threading.CancellationToken cancellationToken = default) => scope.CommitAsync();

    public override System.Threading.Tasks.Task RollbackAsync(System.Threading.CancellationToken cancellationToken = default) => scope.DisposeAsync().AsTask();

    public override System.Threading.Tasks.ValueTask DisposeAsync() => scope.DisposeAsync();

    public override bool SupportsSavepoints => scope.Frame.Transaction.SupportsSavepoints;

    public override void Save(string savepointName) => scope.Frame.Transaction.Save(savepointName);

    public override void Rollback(string savepointName) => scope.Frame.Transaction.Rollback(savepointName);

    public override void Release(string savepointName) => scope.Frame.Transaction.Release(savepointName);
#endif

    protected override void Dispose(bool disposing)
    {
        if (disposing) scope.Dispose();
    }
}
