using System;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Transactions;

/// <summary>
/// transaction を開始し、 進行中の transaction を覚えておく。 <see cref="Connection"/> を使う処理は、 すべてその transaction に入る。
/// request などの処理単位ごとに 1 つ作る。 状態はこの instance だけが持ち、 複数の処理から同時に使うことはできない。
/// </summary>
/// <example>
/// <code>
/// services.AddScoped(_ => new DbTransactionManager(() => new NpgsqlConnection(connectionString)));
/// services.AddScoped&lt;DbConnection&gt;(sp => sp.GetRequiredService&lt;DbTransactionManager&gt;().Connection);
/// </code>
/// </example>
public sealed class DbTransactionManager : IDisposable, IAsyncDisposable
{
    private readonly Func<DbConnection> _connectionFactory;
    private DbConnection? _main;
    private bool _isDisposed;
#if NET
    private int _savepointCount;
#endif

    /// <param name="connectionFactory">
    /// 呼ばれるたびに新しい connection を返す関数。 作った connection は、 この instance が dispose する。
    /// </param>
    public DbTransactionManager(Func<DbConnection> connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        Connection = new TransactionalDbConnection(this);
    }

    /// <summary>repository や Dapper に渡す connection。 作った command には、 進行中の transaction が自動で付く。</summary>
    public TransactionalDbConnection Connection { get; }

    internal TransactionFrame? Current { get; private set; }

    /// <summary>今の処理が使う、 driver の connection。</summary>
    internal DbConnection Physical => Current?.Connection ?? Main;

    internal bool HasConnection => Current is not null || _main is not null;

    private DbConnection Main
    {
        get
        {
            ThrowIfDisposed();
            return _main ??= CreateConnection();
        }
    }

    public DbTransactionScope Begin(Propagation propagation = Propagation.Required, IsolationLevel isolationLevel = IsolationLevel.Unspecified)
        => BeginCoreAsync(propagation, isolationLevel, isAsync: false, CancellationToken.None).GetAwaiter().GetResult();

    public Task<DbTransactionScope> BeginAsync(
        Propagation propagation = Propagation.Required,
        IsolationLevel isolationLevel = IsolationLevel.Unspecified,
        CancellationToken cancellationToken = default)
        => BeginCoreAsync(propagation, isolationLevel, isAsync: true, cancellationToken).AsTask();

    /// <summary>
    /// 処理を transaction の中で実行する。 例外なく終われば commit し、 例外が出れば rollback する。
    /// 進行中の transaction があれば参加する。
    /// </summary>
    public async Task RunAsync(
        Func<Task> body,
        Propagation propagation = Propagation.Required,
        IsolationLevel isolationLevel = IsolationLevel.Unspecified,
        CancellationToken cancellationToken = default)
    {
        if (body is null) throw new ArgumentNullException(nameof(body));
        // ConfigureAwait(false) を付けると、 body が呼び出し元と違う context で始まってしまう
        await using var transaction = await BeginAsync(propagation, isolationLevel, cancellationToken);
        await body();
        await transaction.CommitAsync();
    }

    /// <inheritdoc cref="RunAsync(Func{Task}, Propagation, IsolationLevel, CancellationToken)"/>
    public async Task<T> RunAsync<T>(
        Func<Task<T>> body,
        Propagation propagation = Propagation.Required,
        IsolationLevel isolationLevel = IsolationLevel.Unspecified,
        CancellationToken cancellationToken = default)
    {
        if (body is null) throw new ArgumentNullException(nameof(body));
        await using var transaction = await BeginAsync(propagation, isolationLevel, cancellationToken);
        var result = await body();
        await transaction.CommitAsync();
        return result;
    }

    /// <summary><see cref="RunAsync(Func{Task}, Propagation, IsolationLevel, CancellationToken)"/> の同期版。</summary>
    public void Run(Action body, Propagation propagation = Propagation.Required, IsolationLevel isolationLevel = IsolationLevel.Unspecified)
    {
        if (body is null) throw new ArgumentNullException(nameof(body));
        using var transaction = Begin(propagation, isolationLevel);
        body();
        transaction.Commit();
    }

    /// <inheritdoc cref="Run(Action, Propagation, IsolationLevel)"/>
    public T Run<T>(Func<T> body, Propagation propagation = Propagation.Required, IsolationLevel isolationLevel = IsolationLevel.Unspecified)
    {
        if (body is null) throw new ArgumentNullException(nameof(body));
        // 非同期の処理を渡すと、 終わる前に commit してしまう
        if (typeof(Task).IsAssignableFrom(typeof(T)) || typeof(T) == typeof(ValueTask) || (typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(ValueTask<>)))
        {
            throw new InvalidOperationException("Run commits before an asynchronous operation ends. Use RunAsync.");
        }
        using var transaction = Begin(propagation, isolationLevel);
        var result = body();
        transaction.Commit();
        return result;
    }

    /// <summary>
    /// 常に新しい transaction で実行する (<see cref="Propagation.RequiresNew"/>)。 進行中の transaction が rollback しても、 この処理の変更は残る。
    /// 進行中の transaction があれば別の connection を使うため、 connection を同時に 2 本使う。
    /// </summary>
    /// <example>
    /// <code>
    /// var id = await transactions.RunInNewTransactionAsync(() => NextIdAsync());
    /// </code>
    /// </example>
    public Task RunInNewTransactionAsync(
        Func<Task> body,
        IsolationLevel isolationLevel = IsolationLevel.Unspecified,
        CancellationToken cancellationToken = default)
        => RunAsync(body, Propagation.RequiresNew, isolationLevel, cancellationToken);

    /// <inheritdoc cref="RunInNewTransactionAsync(Func{Task}, IsolationLevel, CancellationToken)"/>
    public Task<T> RunInNewTransactionAsync<T>(
        Func<Task<T>> body,
        IsolationLevel isolationLevel = IsolationLevel.Unspecified,
        CancellationToken cancellationToken = default)
        => RunAsync(body, Propagation.RequiresNew, isolationLevel, cancellationToken);

    /// <summary><see cref="RunInNewTransactionAsync(Func{Task}, IsolationLevel, CancellationToken)"/> の同期版。</summary>
    public void RunInNewTransaction(Action body, IsolationLevel isolationLevel = IsolationLevel.Unspecified)
        => Run(body, Propagation.RequiresNew, isolationLevel);

    /// <inheritdoc cref="RunInNewTransaction(Action, IsolationLevel)"/>
    public T RunInNewTransaction<T>(Func<T> body, IsolationLevel isolationLevel = IsolationLevel.Unspecified)
        => Run(body, Propagation.RequiresNew, isolationLevel);

#if NET
    /// <summary>
    /// 進行中の transaction に savepoint を作って実行し、 失敗したらそこまで戻す (<see cref="Propagation.Nested"/>)。
    /// 例外を catch すれば、 外側は続けて commit できる。 transaction が無ければ開始する。 .NET 8 以降でだけ使える。
    /// </summary>
    public Task RunNestedAsync(
        Func<Task> body,
        IsolationLevel isolationLevel = IsolationLevel.Unspecified,
        CancellationToken cancellationToken = default)
        => RunAsync(body, Propagation.Nested, isolationLevel, cancellationToken);

    /// <inheritdoc cref="RunNestedAsync(Func{Task}, IsolationLevel, CancellationToken)"/>
    public Task<T> RunNestedAsync<T>(
        Func<Task<T>> body,
        IsolationLevel isolationLevel = IsolationLevel.Unspecified,
        CancellationToken cancellationToken = default)
        => RunAsync(body, Propagation.Nested, isolationLevel, cancellationToken);

    /// <summary><see cref="RunNestedAsync(Func{Task}, IsolationLevel, CancellationToken)"/> の同期版。</summary>
    public void RunNested(Action body, IsolationLevel isolationLevel = IsolationLevel.Unspecified)
        => Run(body, Propagation.Nested, isolationLevel);

    /// <inheritdoc cref="RunNested(Action, IsolationLevel)"/>
    public T RunNested<T>(Func<T> body, IsolationLevel isolationLevel = IsolationLevel.Unspecified)
        => Run(body, Propagation.Nested, isolationLevel);
#endif

    /// <summary>進行中の transaction を rollback し、 connection を dispose する。</summary>
    public void Dispose() => DisposeCoreAsync(isAsync: false).GetAwaiter().GetResult();

    public ValueTask DisposeAsync() => DisposeCoreAsync(isAsync: true);

    internal async ValueTask<DbTransactionScope> BeginCoreAsync(Propagation propagation, IsolationLevel level, bool isAsync, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (propagation != Propagation.RequiresNew)
        {
            ThrowIfRollbackOnly();
        }
        switch (propagation)
        {
            case Propagation.Required or Propagation.Mandatory when Current is { } current:
                ThrowIfLevelDiffers(current, level);
                return new DbTransactionScope(this, current, ownsFrame: false);
            case Propagation.Mandatory:
                throw new InvalidOperationException("Propagation.Mandatory requires a transaction, but none is in progress.");
#if NET
            case Propagation.Nested when Current is { } current:
                ThrowIfLevelDiffers(current, level);
                var savepoint = "nullco_" + (++_savepointCount).ToString(CultureInfo.InvariantCulture);
                await Driver.SaveAsync(current.Transaction, savepoint, isAsync, cancellationToken).ConfigureAwait(false);
                Current = new TransactionFrame(current.Connection, current.Transaction, current.RequestedLevel, current) { Savepoint = savepoint };
                return new DbTransactionScope(this, Current, ownsFrame: true);
            case Propagation.Nested:
#endif
            case Propagation.Required or Propagation.RequiresNew:
                Current = await StartAsync(level, isAsync, cancellationToken).ConfigureAwait(false);
                return new DbTransactionScope(this, Current, ownsFrame: true);
            default:
                throw new ArgumentOutOfRangeException(nameof(propagation), propagation, null);
        }
    }

    /// <summary>
    /// 失敗した transaction で SQL を続けさせない。 deadlock などで DB が先に rollback していると、 続きの SQL は transaction の外で確定してしまう。
    /// </summary>
    internal void ThrowIfRollbackOnly()
    {
        if (Current is { IsRollbackOnly: true })
        {
            throw new TransactionRolledBackException("The transaction can neither continue nor be committed because an operation that joined it failed. It will be rolled back. To catch a failure and continue, run the operation in a nested transaction.");
        }
    }

    internal async ValueTask CommitAsync(TransactionFrame frame, bool isAsync)
    {
        if (Current != frame || frame.Participants > 0)
        {
            throw new InvalidOperationException("A transaction scope started inside this one has not ended. Check that every asynchronous call inside the transaction is awaited.");
        }
        ThrowIfRollbackOnly();
#if NET
        if (frame.Savepoint is { } savepoint)
        {
            await Driver.ReleaseAsync(frame.Transaction, savepoint, isAsync).ConfigureAwait(false);
            Leave(frame);
            return;
        }
#endif
        try
        {
            await Driver.CommitAsync(frame.Transaction, isAsync).ConfigureAwait(false);
        }
        finally
        {
            await EndAsync(frame, isAsync).ConfigureAwait(false);
        }
    }

    internal async ValueTask RollbackAsync(TransactionFrame frame, bool isAsync)
    {
        // await を忘れた内側の処理が残っていることがある
        while (!frame.IsEnded && Current is { } current)
        {
#if NET
            if (current.Savepoint is { } savepoint)
            {
                Leave(current);
                try
                {
                    await Driver.RollbackAsync(current.Transaction, savepoint, isAsync).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 元の例外を隠さないよう投げない。 戻せなかった変更が commit されるのは防ぐ
                    current.Outer!.IsRollbackOnly = true;
                }
                continue;
            }
#endif
            await EndAsync(current, isAsync).ConfigureAwait(false);
        }
    }

    private async ValueTask<TransactionFrame> StartAsync(IsolationLevel level, bool isAsync, CancellationToken cancellationToken)
    {
        var outer = Current;
        var connection = outer is null ? Main : CreateConnection();
        if (outer is not null && (connection == outer.Connection || connection == _main))
        {
            throw new InvalidOperationException("Propagation.RequiresNew needs a second connection, but the connection factory returned the same one. Return a new connection from each call.");
        }
        var opened = false;
        try
        {
            if (connection.State != ConnectionState.Open)
            {
                await Driver.OpenAsync(connection, isAsync, cancellationToken).ConfigureAwait(false);
                opened = true;
            }
            var transaction = await Driver.BeginAsync(connection, level, isAsync, cancellationToken).ConfigureAwait(false);
            return new TransactionFrame(connection, transaction, level, outer) { OwnsConnection = outer is not null, OpenedConnection = opened };
        }
        catch
        {
            if (outer is not null || opened)
            {
                await Driver.CloseAsync(connection, dispose: outer is not null, isAsync).ConfigureAwait(false);
            }
            throw;
        }
    }

    /// <summary>transaction を dispose し、 そのために開いた connection を閉じる。 未 commit なら rollback になる。</summary>
    private async ValueTask EndAsync(TransactionFrame frame, bool isAsync)
    {
        Leave(frame);
        var isReusable = true;
        try
        {
            await Driver.DisposeAsync(frame.Transaction, isAsync).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 元の例外を隠さないよう投げない。 connection を閉じれば、 DB が rollback する
            isReusable = false;
        }
        if (frame.OwnsConnection || frame.OpenedConnection || !isReusable)
        {
            await Driver.CloseAsync(frame.Connection, dispose: frame.OwnsConnection, isAsync).ConfigureAwait(false);
        }
    }

    private void Leave(TransactionFrame frame)
    {
        frame.IsEnded = true;
        Current = frame.Outer;
    }

    private async ValueTask DisposeCoreAsync(bool isAsync)
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        while (Current is { } current)
        {
            await RollbackAsync(current, isAsync).ConfigureAwait(false);
        }
        if (_main is { } main)
        {
            _main = null;
            await Driver.CloseAsync(main, dispose: true, isAsync).ConfigureAwait(false);
        }
    }

    private DbConnection CreateConnection()
        => _connectionFactory() ?? throw new InvalidOperationException("The connection factory returned null.");

    private static void ThrowIfLevelDiffers(TransactionFrame current, IsolationLevel level)
    {
        if (level != IsolationLevel.Unspecified && level != current.RequestedLevel && level != current.Transaction.IsolationLevel)
        {
            throw new InvalidOperationException(
                $"The transaction in progress uses isolation level {current.Transaction.IsolationLevel}, so an operation that requires {level} cannot join it. Set the level where the transaction starts, or run the operation in a new transaction.");
        }
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed) throw new ObjectDisposedException(nameof(DbTransactionManager));
    }
}
