using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Transactions;

#if !NET
#pragma warning disable CS1998 // 待つ API が無い
#endif

/// <summary>
/// ADO.NET の呼び出しを同期と非同期で共有する。 <c>isAsync</c> が false なら同期 API だけを呼び、 返す値は常に完了済みになる。
/// netstandard2.0 の ADO.NET には transaction の非同期 API が無いため、 非同期でも同期 API を呼ぶ。
/// </summary>
internal static class Driver
{
    public static async ValueTask OpenAsync(DbConnection connection, bool isAsync, CancellationToken cancellationToken)
    {
        if (isAsync)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            connection.Open();
        }
    }

    public static async ValueTask<DbTransaction> BeginAsync(DbConnection connection, IsolationLevel level, bool isAsync, CancellationToken cancellationToken)
    {
#if NET
        if (isAsync)
        {
            return await connection.BeginTransactionAsync(level, cancellationToken).ConfigureAwait(false);
        }
#endif
        return connection.BeginTransaction(level);
    }

    /// <summary>途中でやめると確定したかどうか分からなくなるため、 キャンセルは受け付けない。</summary>
    public static async ValueTask CommitAsync(DbTransaction transaction, bool isAsync)
    {
#if NET
        if (isAsync)
        {
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return;
        }
#endif
        transaction.Commit();
    }

    public static async ValueTask DisposeAsync(DbTransaction transaction, bool isAsync)
    {
#if NET
        if (isAsync)
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
            return;
        }
#endif
        transaction.Dispose();
    }

    public static async ValueTask CloseAsync(DbConnection connection, bool dispose, bool isAsync)
    {
#if NET
        if (isAsync)
        {
            await (dispose ? connection.DisposeAsync() : new ValueTask(connection.CloseAsync())).ConfigureAwait(false);
            return;
        }
#endif
        if (dispose)
        {
            connection.Dispose();
        }
        else
        {
            connection.Close();
        }
    }

#if NET
    public static async ValueTask SaveAsync(DbTransaction transaction, string savepoint, bool isAsync, CancellationToken cancellationToken)
    {
        if (isAsync)
        {
            await transaction.SaveAsync(savepoint, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            transaction.Save(savepoint);
        }
    }

    public static async ValueTask RollbackAsync(DbTransaction transaction, string savepoint, bool isAsync)
    {
        if (isAsync)
        {
            await transaction.RollbackAsync(savepoint).ConfigureAwait(false);
        }
        else
        {
            transaction.Rollback(savepoint);
        }
    }

    /// <summary>savepoint を消す文が無い DB (SQL Server、 Oracle) では、 driver は何もしない。</summary>
    public static async ValueTask ReleaseAsync(DbTransaction transaction, string savepoint, bool isAsync)
    {
        if (isAsync)
        {
            await transaction.ReleaseAsync(savepoint).ConfigureAwait(false);
        }
        else
        {
            transaction.Release(savepoint);
        }
    }
#endif
}
