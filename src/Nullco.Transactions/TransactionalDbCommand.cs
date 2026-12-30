using System;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Transactions;

/// <summary>
/// 実行する時点の transaction に入る command。 transaction を引数で渡すコードと渡さないコードの両方を受け付けるため、
/// driver の command をそのまま返さずに包む。
/// </summary>
public sealed class TransactionalDbCommand : DbCommand
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> BindByNameProperties = new();

    private readonly DbTransactionManager _manager;
    private DbTransaction? _transaction;

    internal TransactionalDbCommand(DbTransactionManager manager, DbCommand inner)
    {
        _manager = manager;
        Inner = inner;
    }

    /// <summary>driver の command。 driver 固有のプロパティに使う。</summary>
    public DbCommand Inner { get; }

    [AllowNull]
    public override string CommandText
    {
        get => Inner.CommandText;
        set => Inner.CommandText = value;
    }

    public override int CommandTimeout
    {
        get => Inner.CommandTimeout;
        set => Inner.CommandTimeout = value;
    }

    public override CommandType CommandType
    {
        get => Inner.CommandType;
        set => Inner.CommandType = value;
    }

    public override bool DesignTimeVisible
    {
        get => Inner.DesignTimeVisible;
        set => Inner.DesignTimeVisible = value;
    }

    public override UpdateRowSource UpdatedRowSource
    {
        get => Inner.UpdatedRowSource;
        set => Inner.UpdatedRowSource = value;
    }

    /// <summary>
    /// ODP.NET で、 parameter を名前で対応させる。 Nullco と Dapper はこの名前のプロパティを探して true にする。
    /// 他の driver では何もしない。
    /// </summary>
    public bool BindByName
    {
        get => BindByNameProperty?.GetValue(Inner) is true;
        set => BindByNameProperty?.SetValue(Inner, value);
    }

    private PropertyInfo? BindByNameProperty => BindByNameProperties.GetOrAdd(
        Inner.GetType(),
        static type => type.GetProperty("BindByName", BindingFlags.Instance | BindingFlags.Public) is { CanWrite: true } property && property.PropertyType == typeof(bool) ? property : null);

    protected override DbConnection? DbConnection
    {
        get => _manager.Connection;
        set
        {
            if (value is not null && value != _manager.Connection)
            {
                throw new InvalidOperationException("A command created from a TransactionalDbConnection cannot be moved to another connection.");
            }
        }
    }

    protected override DbTransaction? DbTransaction
    {
        get => _transaction;
        set => _transaction = value;
    }

    protected override DbParameterCollection DbParameterCollection => Inner.Parameters;

    public override void Cancel() => Inner.Cancel();

    public override void Prepare()
    {
        Enlist();
        Inner.Prepare();
    }

    public override int ExecuteNonQuery()
    {
        Enlist();
        return Inner.ExecuteNonQuery();
    }

    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        Enlist();
        return Inner.ExecuteNonQueryAsync(cancellationToken);
    }

    public override object? ExecuteScalar()
    {
        Enlist();
        return Inner.ExecuteScalar();
    }

    public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        Enlist();
        return Inner.ExecuteScalarAsync(cancellationToken);
    }

    protected override DbParameter CreateDbParameter() => Inner.CreateParameter();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        Enlist();
        return Inner.ExecuteReader(KeepOpen(behavior));
    }

    protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        Enlist();
        return Inner.ExecuteReaderAsync(KeepOpen(behavior), cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Inner.Dispose();
    }

    /// <summary>reader を閉じたときに、 transaction の connection まで閉じないようにする。</summary>
    private CommandBehavior KeepOpen(CommandBehavior behavior)
        => _manager.Current is null ? behavior : behavior & ~CommandBehavior.CloseConnection;

    /// <summary>command を作った後に transaction が始まることも終わることもあるため、 実行の直前に合わせる。</summary>
    private void Enlist()
    {
        _manager.ThrowIfRollbackOnly();
        var current = _manager.Current?.Transaction;
        if (_transaction is TransactionalDbTransaction { IsCompleted: true })
        {
            throw new InvalidOperationException("The transaction of the command has already been completed.");
        }
        if (_transaction is TransactionalDbTransaction joined ? joined.Connection != _manager.Connection : _transaction is not null && current is not null && _transaction != current)
        {
            throw new InvalidOperationException("The command has a transaction of another connection.");
        }
        var expected = current ?? (_transaction is TransactionalDbTransaction ? null : _transaction);
        var connection = _manager.Physical;
        if (Inner.Connection != connection)
        {
            Inner.Transaction = null;
            Inner.Connection = connection;
        }
        if (Inner.Transaction != expected)
        {
            Inner.Transaction = expected;
        }
    }
}
