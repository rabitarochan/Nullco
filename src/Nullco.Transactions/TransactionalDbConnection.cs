using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Transactions;

/// <summary>
/// <see cref="DbTransactionManager"/> の transaction に自動で入る connection。
/// <see cref="DbConnection.BeginTransaction()"/> は、 進行中の transaction があれば参加し、 無ければ開始する。
/// transaction の途中の open、 close、 dispose は無視する。
/// </summary>
public sealed class TransactionalDbConnection : DbConnection
{
    private readonly DbTransactionManager _manager;

    internal TransactionalDbConnection(DbTransactionManager manager) => _manager = manager;

    /// <summary>
    /// 今の処理が使う、 driver の connection。 <c>COPY</c> など driver 固有の機能に使う。
    /// <see cref="Propagation.RequiresNew"/> の中では別の connection になるため、 使うたびに取得する。
    /// </summary>
    public DbConnection Inner => _manager.Physical;

    [AllowNull]
    public override string ConnectionString
    {
        get => Inner.ConnectionString;
        set => Inner.ConnectionString = value;
    }

    public override int ConnectionTimeout => Inner.ConnectionTimeout;

    public override string Database => Inner.Database;

    public override string DataSource => Inner.DataSource;

    public override string ServerVersion => Inner.ServerVersion;

    public override ConnectionState State => _manager.HasConnection ? Inner.State : ConnectionState.Closed;

    public override void ChangeDatabase(string databaseName) => Inner.ChangeDatabase(databaseName);

    public override void Open()
    {
        if (!IsOpenInTransaction()) Inner.Open();
    }

    public override Task OpenAsync(CancellationToken cancellationToken)
        => IsOpenInTransaction() ? Task.CompletedTask : Inner.OpenAsync(cancellationToken);

    public override void Close()
    {
        if (_manager.Current is null && _manager.HasConnection) Inner.Close();
    }

    public override void EnlistTransaction(System.Transactions.Transaction? transaction) => Inner.EnlistTransaction(transaction);

    public override DataTable GetSchema() => Inner.GetSchema();

    public override DataTable GetSchema(string collectionName) => Inner.GetSchema(collectionName);

    public override DataTable GetSchema(string collectionName, string?[] restrictionValues) => Inner.GetSchema(collectionName, restrictionValues);

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        => new TransactionalDbTransaction(this, _manager.Begin(Propagation.Required, isolationLevel));

#if NET
    public override Task CloseAsync() => _manager.Current is null && _manager.HasConnection ? Inner.CloseAsync() : Task.CompletedTask;

    protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
        => new TransactionalDbTransaction(this, await _manager.BeginAsync(Propagation.Required, isolationLevel, cancellationToken).ConfigureAwait(false));
#endif

    protected override DbCommand CreateDbCommand() => new TransactionalDbCommand(_manager, Inner.CreateCommand());

    private bool IsOpenInTransaction()
    {
        if (_manager.Current is not { } current)
        {
            return false;
        }
        // 開き直すと、 続きの SQL が transaction の外で確定してしまう
        return current.Connection.State != ConnectionState.Closed
            ? true
            : throw new InvalidOperationException("The connection was closed during the transaction, so its changes are lost. It cannot be reopened until the transaction ends.");
    }

    /// <summary>driver の connection は <see cref="DbTransactionManager"/> が dispose する。 ここでは閉じるだけにする。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
    }
}
