using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Nullco.Transactions.Tests;

/// <summary>1 つの connection を使う SQLite で確かめる。 DB ごとの違いは Nullco.IntegrationTests で確かめる。</summary>
public sealed class TransactionManagerTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db");
    private DbTransactionManager _manager = null!;

    private DbConnection Connection => _manager.Connection;

    public async Task InitializeAsync()
    {
        _manager = new DbTransactionManager(() => Create(_path));
        await Connection.ExecuteAsync("CREATE TABLE notes (body TEXT NOT NULL)");
    }

    public async Task DisposeAsync()
    {
        await _manager.DisposeAsync();
        File.Delete(_path);
    }

    [Fact]
    public async Task Uncommitted_scope_rolls_back()
    {
        await using (await _manager.BeginAsync()) await Insert("a");
        Assert.Equal(0, Count());

        await using (var scope = await _manager.BeginAsync())
        {
            await Insert("a");
            await scope.CommitAsync();
        }
        Assert.Equal(1, Count());
    }

    [Fact]
    public void Synchronous_scope_behaves_the_same()
    {
        using (_manager.Begin()) Connection.Execute("INSERT INTO notes VALUES ('a')");
        Assert.Equal(0, Count());

        using (var scope = _manager.Begin())
        {
            Connection.Execute("INSERT INTO notes VALUES ('a')");
            scope.Commit();
        }
        Assert.Equal(1, Count());
    }

    [Fact]
    public async Task Connection_opened_for_the_transaction_is_closed_afterwards()
    {
        Assert.Equal(ConnectionState.Closed, Connection.State);
        await using (var scope = await _manager.BeginAsync())
        {
            Assert.Equal(ConnectionState.Open, Connection.State);
            await scope.CommitAsync();
            Assert.Equal(ConnectionState.Closed, Connection.State);
        }

        await Connection.OpenAsync();
        await using (var scope = await _manager.BeginAsync()) await scope.CommitAsync();
        Assert.Equal(ConnectionState.Open, Connection.State);
    }

    [Fact]
    public async Task Closing_or_disposing_the_connection_does_not_end_the_transaction()
    {
        await using (var scope = await _manager.BeginAsync())
        {
            await using (var connection = _manager.Connection) await Insert("a");
            await Connection.CloseAsync();
            await using (var reader = await Command("SELECT body FROM notes").ExecuteReaderAsync(CommandBehavior.CloseConnection)) await reader.ReadAsync();
            await Insert("b");
            await scope.CommitAsync();
        }
        Assert.Equal(2, Count());
    }

    [Fact]
    public async Task Failed_participant_prevents_the_outer_commit()
    {
        await using (var outer = await _manager.BeginAsync())
        {
            await Insert("a");
            await using (await _manager.BeginAsync()) { }
            await Assert.ThrowsAsync<TransactionRolledBackException>(outer.CommitAsync);
        }
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Nested_scope_returns_to_its_savepoint_even_when_a_participant_failed_inside()
    {
        await using (var outer = await _manager.BeginAsync())
        {
            await Insert("kept");
            await using (await _manager.BeginAsync(Propagation.Nested))
            {
                await Insert("dropped");
                await using (await _manager.BeginAsync()) await Insert("dropped too");
            }
            await using (var nested = await _manager.BeginAsync(Propagation.Nested))
            {
                await Insert("kept as well");
                await nested.CommitAsync();
            }
            await outer.CommitAsync();
        }
        Assert.Equal(["kept", "kept as well"], Connection.Query<string>("SELECT body FROM notes ORDER BY body"));
    }

    [Fact]
    public async Task Nested_and_requires_new_start_a_transaction_when_there_is_none()
    {
        foreach (var propagation in new[] { Propagation.Nested, Propagation.RequiresNew })
        {
            await using var scope = await _manager.BeginAsync(propagation);
            await Insert("a");
            await scope.CommitAsync();
        }
        Assert.Equal(2, Count());
    }

    [Fact]
    public async Task Run_commits_or_rolls_back_and_returns_the_value()
    {
        await _manager.RunAsync(() => Insert("a"));
        _manager.Run(() => { Connection.Execute("INSERT INTO notes VALUES ('b')"); });
        Assert.Equal(2, _manager.Run(() => Connection.ExecuteScalar<int>("SELECT COUNT(*) FROM notes")));
        Assert.Equal(2, await _manager.RunAsync(() => Connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM notes")));

        await Assert.ThrowsAsync<FormatException>(() => _manager.RunAsync(async () =>
        {
            await Insert("c");
            throw new FormatException();
        }));
        Assert.Throws<FormatException>(() => _manager.Run(() =>
        {
            Connection.Execute("INSERT INTO notes VALUES ('d')");
            throw new FormatException();
        }));
        Assert.Equal(2, Count());
    }

    [Fact]
    public async Task Named_methods_choose_the_propagation()
    {
        await _manager.RunAsync(async () =>
        {
            await _manager.RunNestedAsync(() => Insert("a"));
            Assert.Equal(1, await _manager.RunNestedAsync(() => Connection.ExecuteAsync("INSERT INTO notes VALUES ('b')")));
            _manager.RunNested(() => { Connection.Execute("INSERT INTO notes VALUES ('c')"); });
            Assert.Equal(1, _manager.RunNested(() => Connection.Execute("INSERT INTO notes VALUES ('d')")));
            await Assert.ThrowsAsync<FormatException>(() => _manager.RunNestedAsync(async () =>
            {
                await Insert("dropped");
                throw new FormatException();
            }));
            Assert.Throws<FormatException>(() => _manager.RunNested(() =>
            {
                Connection.Execute("INSERT INTO notes VALUES ('dropped')");
                throw new FormatException();
            }));
        });
        Assert.Equal(4, Count());

        // SQLite は同じ file に 2 つの書き込み transaction を持てないため、 connection ごとに別の DB にする
        await using var manager = new DbTransactionManager(() => new SqliteConnection("Data Source=:memory:"));
        await manager.RunAsync(async () =>
        {
            var outer = manager.Connection.Inner;
            Assert.NotSame(outer, await manager.RunInNewTransactionAsync(() => Task.FromResult(manager.Connection.Inner)));
            Assert.NotSame(outer, manager.RunInNewTransaction(() => manager.Connection.Inner));
            await manager.RunInNewTransactionAsync(async () =>
            {
                await Task.Yield();
                Assert.NotSame(outer, manager.Connection.Inner);
            });
            manager.RunInNewTransaction(() => { Assert.NotSame(outer, manager.Connection.Inner); });
            Assert.Same(outer, manager.Connection.Inner);
        });
    }

    [Fact]
    public async Task Nothing_runs_in_a_transaction_whose_participant_failed()
    {
        await Assert.ThrowsAsync<TransactionRolledBackException>(() => _manager.RunAsync(async () =>
        {
            await Assert.ThrowsAsync<FormatException>(() => _manager.RunAsync(() => throw new FormatException()));
            await Assert.ThrowsAsync<TransactionRolledBackException>(() => Insert("a"));
            await Assert.ThrowsAsync<TransactionRolledBackException>(() => _manager.RunNestedAsync(() => Insert("b")));
        }));
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Nothing_is_kept_after_the_database_ended_the_transaction()
    {
        await Assert.ThrowsAsync<TransactionRolledBackException>(() => _manager.RunAsync(async () =>
        {
            await Insert("a");
            // MySQL の deadlock と同じく、 savepoint ごと transaction が消える
            await Assert.ThrowsAsync<FormatException>(() => _manager.RunNestedAsync(async () =>
            {
                await Connection.ExecuteAsync("ROLLBACK");
                throw new FormatException();
            }));
            await Assert.ThrowsAsync<TransactionRolledBackException>(() => Insert("b"));
        }));
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Code_that_opens_and_closes_the_connection_joins()
    {
        await _manager.RunAsync(async () =>
        {
            await Connection.OpenAsync();
            Connection.Open();
            await Insert("a");
            await Connection.CloseAsync();
            await Insert("b");
        });
        Assert.Equal(2, Count());
    }

    [Fact]
    public async Task Connection_lost_during_the_transaction_is_not_reopened()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.RunAsync(async () =>
        {
            await Insert("a");
            _manager.Connection.Inner.Close();
            await Insert("b"); // Dapper は、 閉じた connection を開き直そうとする
        }));
        Assert.Equal(0, Count());
    }

    [Fact]
    public void Synchronous_run_rejects_asynchronous_operations()
    {
        Action task = () => _manager.Run(() => Insert("a"));
        Action valueTask = () => _manager.Run(() => new ValueTask<int>(1));
        Assert.Throws<InvalidOperationException>(task);
        Assert.Throws<InvalidOperationException>(valueTask);
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Mandatory_needs_a_transaction()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.BeginAsync(Propagation.Mandatory));
        await using var outer = await _manager.BeginAsync();
        await using var inner = await _manager.BeginAsync(Propagation.Mandatory);
        await inner.CommitAsync();
        await outer.CommitAsync();
    }

    [Fact]
    public async Task Requires_new_uses_another_connection()
    {
        // SQLite は同じ file に 2 つの書き込み transaction を持てないため、 2 本目は別の DB にする
        var second = _path + ".second";
        try
        {
            using (var setup = Create(second)) setup.Execute("CREATE TABLE notes (body TEXT NOT NULL)");
            var paths = new Queue<string>([_path, second]);
            await using (var manager = new DbTransactionManager(() => Create(paths.Dequeue())))
            {
                await using (await manager.BeginAsync())
                {
                    var command = manager.Connection.CreateCommand();
                    command.CommandText = "INSERT INTO notes VALUES ('x')";
                    await command.ExecuteNonQueryAsync();
                    await using (var inner = await manager.BeginAsync(Propagation.RequiresNew))
                    {
                        // 外側で作った command も、 実行する時点の transaction に入る
                        await command.ExecuteNonQueryAsync();
                        await inner.CommitAsync();
                    }
                    await command.ExecuteNonQueryAsync();
                }
            }
            Assert.Equal(0, Count());
            using var check = Create(second);
            Assert.Equal(1, check.ExecuteScalar<long>("SELECT COUNT(*) FROM notes"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(second);
        }
    }

    [Fact]
    public async Task Requires_new_rejects_a_factory_that_reuses_the_connection()
    {
        var connection = Create(_path);
        await using var manager = new DbTransactionManager(() => connection);
        await using var outer = await manager.BeginAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.BeginAsync(Propagation.RequiresNew));
        await outer.CommitAsync();
    }

    [Fact]
    public async Task Joining_with_another_isolation_level_is_an_error()
    {
        // SQLite は ReadCommitted を Serializable に変える。 同じ指定での参加は受け付ける
        await using var outer = await _manager.BeginAsync(isolationLevel: IsolationLevel.ReadCommitted);
        await using (var same = await _manager.BeginAsync(isolationLevel: IsolationLevel.ReadCommitted)) await same.CommitAsync();
        await using (var actual = await _manager.BeginAsync(isolationLevel: IsolationLevel.Serializable)) await actual.CommitAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.BeginAsync(isolationLevel: IsolationLevel.ReadUncommitted));
        await outer.CommitAsync();
    }

    [Fact]
    public async Task Outer_commit_fails_while_an_inner_scope_is_open()
    {
        foreach (var propagation in new[] { Propagation.Required, Propagation.Nested })
        {
            await using (var outer = await _manager.BeginAsync())
            {
                var forgotten = await _manager.BeginAsync(propagation);
                await Insert("a");
                await Assert.ThrowsAsync<InvalidOperationException>(outer.CommitAsync);
                await outer.DisposeAsync();
                await Assert.ThrowsAsync<InvalidOperationException>(forgotten.CommitAsync);
            }
            Assert.Equal(0, Count());
        }
    }

    [Fact]
    public async Task Scope_can_be_committed_only_once()
    {
        await using var scope = await _manager.BeginAsync();
        await scope.CommitAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(scope.CommitAsync);
    }

    [Fact]
    public async Task Ado_net_transaction_starts_or_joins()
    {
        await Connection.OpenAsync();
        await using (var transaction = await Connection.BeginTransactionAsync())
        {
            await Connection.ExecuteAsync("INSERT INTO notes VALUES ('a')", transaction: transaction);
            await transaction.CommitAsync();
            Assert.Null(transaction.Connection);
        }
        Assert.Equal(1, Count());

        await using (await _manager.BeginAsync())
        {
            using var joined = Connection.BeginTransaction();
            Connection.Execute("INSERT INTO notes VALUES ('b')", transaction: joined);
            joined.Commit();
        }
        Assert.Equal(1, Count());

        await using (var outer = await _manager.BeginAsync())
        {
            using (var joined = Connection.BeginTransaction()) joined.Rollback();
            await Assert.ThrowsAsync<TransactionRolledBackException>(outer.CommitAsync);
        }
    }

    [Fact]
    public async Task Completed_or_foreign_transaction_is_rejected()
    {
        await Connection.OpenAsync();
        var completed = Connection.BeginTransaction();
        completed.Commit();
        Assert.Throws<InvalidOperationException>(() => Connection.Execute("INSERT INTO notes VALUES ('a')", transaction: completed));

        await using var other = new DbTransactionManager(() => Create(":memory:"));
        other.Connection.Open();
        using var foreign = other.Connection.BeginTransaction();
        Assert.Throws<InvalidOperationException>(() => Connection.Execute("INSERT INTO notes VALUES ('a')", transaction: foreign));
    }

    [Fact]
    public async Task Command_created_before_the_transaction_joins_it()
    {
        await Connection.OpenAsync();
        await using var command = Command("INSERT INTO notes VALUES ('a')");
        await using (await _manager.BeginAsync()) await command.ExecuteNonQueryAsync();
        Assert.Equal(0, Count());
        await command.ExecuteNonQueryAsync();
        Assert.Equal(1, Count());
    }

    [Fact]
    public async Task Disposing_the_manager_rolls_back_and_allows_later_disposal_of_the_connection()
    {
        var manager = new DbTransactionManager(() => Create(_path));
        await manager.BeginAsync();
        await manager.Connection.ExecuteAsync("INSERT INTO notes VALUES ('a')");
        await manager.DisposeAsync();
        // DI container は connection も dispose する。 順番は決まっていない
        await manager.Connection.DisposeAsync();
        manager.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.BeginAsync());
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Failure_to_begin_leaves_no_transaction()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _manager.BeginAsync(cancellationToken: cancelled.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.BeginAsync(isolationLevel: IsolationLevel.Chaos));
        Assert.Equal(ConnectionState.Closed, Connection.State);
        await Insert("a");
        Assert.Equal(1, Count());
    }

    private static SqliteConnection Create(string path) => new($"Data Source={path};Pooling=False");

    private DbCommand Command(string sql)
    {
        var command = Connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private Task Insert(string body) => Connection.ExecuteAsync("INSERT INTO notes VALUES (@body)", new { body });

    private long Count()
    {
        using var connection = Create(_path);
        return connection.ExecuteScalar<long>("SELECT COUNT(*) FROM notes");
    }
}
