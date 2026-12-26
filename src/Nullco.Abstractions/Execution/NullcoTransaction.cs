using System;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary>
/// 1 つの <see cref="DbConnection"/> に紐づく transaction scope。 同じ connection を使う全 repository が自動で参加する。
/// 既に scope がある connection で <see cref="Begin"/> を呼ぶと外側に参加し (Spring の REQUIRED)、
/// 参加した側が <see cref="Commit"/> せずに dispose すると、 外側の commit は失敗する。
/// </summary>
/// <example>
/// <code>
/// using var tx = NullcoTransaction.Begin(connection);
/// orders.Save(order);
/// customers.Save(customer);
/// tx.Commit();
/// </code>
/// </example>
public sealed class NullcoTransaction : IDisposable, IAsyncDisposable
{
    private static readonly ConditionalWeakTable<DbConnection, Root> Active = new();

    private readonly Root? _root;
    private readonly bool _isOwner;
    private bool _completed;

    private NullcoTransaction(Root? root, bool isOwner)
    {
        _root = root;
        _isOwner = isOwner;
    }

    /// <summary>transaction を開始する。 connection が閉じていれば開く。</summary>
    public static NullcoTransaction Begin(DbConnection connection, IsolationLevel isolationLevel = IsolationLevel.Unspecified)
    {
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }
        return Start(connection, isolationLevel);
    }

    /// <summary>transaction を開始する。 connection が閉じていれば非同期に開く。</summary>
    public static async Task<NullcoTransaction> BeginAsync(
        DbConnection connection,
        IsolationLevel isolationLevel = IsolationLevel.Unspecified,
        CancellationToken cancellationToken = default)
    {
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        return Start(connection, isolationLevel);
    }

    /// <summary>
    /// 自前で開始した <see cref="DbTransaction"/> に repository を参加させる。
    /// commit / rollback は呼び出し側の責務のまま。 戻り値を dispose すると登録を解除する。
    /// </summary>
    public static IDisposable Use(DbTransaction transaction)
    {
        if (transaction is null) throw new ArgumentNullException(nameof(transaction));
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has already been completed.");
        if (Find(connection) is not null)
        {
            throw new InvalidOperationException("The connection already has an active Nullco transaction.");
        }
        var root = new Root(connection, transaction, isExternal: true);
        Active.Add(connection, root);
        return new Registration(root);
    }

    /// <summary>connection で進行中の transaction。 無ければ <c>null</c>。</summary>
    public static DbTransaction? Current(DbConnection connection) => Find(connection)?.Transaction;

    /// <summary>生成コード用。 connection に進行中の transaction があれば command に設定する。</summary>
    public static void Enlist(DbCommand command)
    {
        if (command.Connection is { } connection && Find(connection) is { } root)
        {
            command.Transaction = root.Transaction;
        }
    }

    public void Commit()
    {
        if (_completed)
        {
            throw new InvalidOperationException("The transaction scope has already been completed.");
        }
        if (_isOwner && _root is not null)
        {
            if (_root.IsRollbackOnly)
            {
                throw new NullcoDataException("The transaction was marked rollback-only because a participating operation failed.");
            }
            _root.Transaction.Commit();
        }
        _completed = true;
    }

    /// <summary>commit せずに dispose すると rollback する。</summary>
    public void Dispose()
    {
        if (_root is null)
        {
            return;
        }
        if (!_isOwner)
        {
            if (!_completed)
            {
                _root.IsRollbackOnly = true;
                _completed = true;
            }
            return;
        }
        Active.Remove(_root.Connection);
        // 未 commit の DbTransaction は Dispose で rollback される
        _root.Transaction.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }

    private static NullcoTransaction Start(DbConnection connection, IsolationLevel isolationLevel)
    {
        if (Find(connection) is { } existing)
        {
            return new NullcoTransaction(existing, isOwner: false);
        }
        if (System.Transactions.Transaction.Current is not null)
        {
            // TransactionScope に参加済みの connection では local transaction を開始できない
            return new NullcoTransaction(null, isOwner: false);
        }
        DbTransaction transaction;
        try
        {
            transaction = connection.BeginTransaction(isolationLevel);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(
                "Could not begin a transaction. If the connection already has a DbTransaction, register it with NullcoTransaction.Use(transaction).", ex);
        }
        var root = new Root(connection, transaction, isExternal: false);
        Active.Add(connection, root);
        return new NullcoTransaction(root, isOwner: true);
    }

    private static Root? Find(DbConnection connection)
    {
        if (!Active.TryGetValue(connection, out var root))
        {
            return null;
        }
        if (root.IsExternal && root.Transaction.Connection is null)
        {
            // 登録解除より先に commit / rollback 済み
            Active.Remove(connection);
            return null;
        }
        return root;
    }

    private sealed class Root(DbConnection connection, DbTransaction transaction, bool isExternal)
    {
        public DbConnection Connection { get; } = connection;

        public DbTransaction Transaction { get; } = transaction;

        public bool IsExternal { get; } = isExternal;

        public bool IsRollbackOnly { get; set; }
    }

    private sealed class Registration(Root root) : IDisposable
    {
        public void Dispose()
        {
            if (Active.TryGetValue(root.Connection, out var current) && ReferenceEquals(current, root))
            {
                Active.Remove(root.Connection);
            }
        }
    }
}
