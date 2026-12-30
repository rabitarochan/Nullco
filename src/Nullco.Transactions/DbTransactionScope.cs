using System;
using System.Threading.Tasks;

namespace Nullco.Transactions;

/// <summary>
/// <see cref="DbTransactionManager"/> で開始または参加した transaction。
/// commit せずに dispose すると、 開始した側なら rollback し、 参加した側なら外側の commit を失敗させる。
/// </summary>
public sealed class DbTransactionScope : IDisposable, IAsyncDisposable
{
    private readonly DbTransactionManager _manager;
    private bool _isCommitted;
    private bool _isDisposed;

    internal DbTransactionScope(DbTransactionManager manager, TransactionFrame frame, bool ownsFrame)
    {
        _manager = manager;
        Frame = frame;
        OwnsFrame = ownsFrame;
        if (!ownsFrame) frame.Participants++;
    }

    internal TransactionFrame Frame { get; }

    /// <summary>自分が開始したか。 false なら、 外側の transaction に参加している。</summary>
    internal bool OwnsFrame { get; }

    internal bool IsCompleted => _isCommitted || _isDisposed;

    /// <exception cref="TransactionRolledBackException">参加した処理が失敗しているため、 commit できない。</exception>
    public void Commit() => CommitCoreAsync(isAsync: false).GetAwaiter().GetResult();

    /// <summary>途中でやめると確定したかどうか分からなくなるため、 CancellationToken は受け取らない。</summary>
    /// <exception cref="TransactionRolledBackException">参加した処理が失敗しているため、 commit できない。</exception>
    public Task CommitAsync() => CommitCoreAsync(isAsync: true).AsTask();

    public void Dispose() => DisposeCoreAsync(isAsync: false).GetAwaiter().GetResult();

    public ValueTask DisposeAsync() => DisposeCoreAsync(isAsync: true);

    private async ValueTask CommitCoreAsync(bool isAsync)
    {
        if (IsCompleted)
        {
            throw new InvalidOperationException("The transaction scope has already been completed.");
        }
        if (Frame.IsEnded)
        {
            throw new InvalidOperationException("The transaction ended before this scope did. Check that every asynchronous call inside the transaction is awaited.");
        }
        if (OwnsFrame)
        {
            await _manager.CommitAsync(Frame, isAsync).ConfigureAwait(false);
        }
        else
        {
            Frame.Participants--;
        }
        _isCommitted = true;
    }

    private async ValueTask DisposeCoreAsync(bool isAsync)
    {
        if (IsCompleted)
        {
            return;
        }
        _isDisposed = true;
        if (OwnsFrame)
        {
            await _manager.RollbackAsync(Frame, isAsync).ConfigureAwait(false);
        }
        else
        {
            Frame.Participants--;
            Frame.IsRollbackOnly = true;
        }
    }
}
