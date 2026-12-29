using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Nullco.Transactions.Tests;

/// <summary>生成したコードを実行して確かめる。</summary>
public sealed class TransactionalMethodTests
{
    private readonly DbConnection _connection = new SqliteConnection("Data Source=:memory:");
    private readonly DbTransactionManager _manager;
    private readonly NoteService _service;

    public TransactionalMethodTests()
    {
        _connection.Open();
        _connection.Execute("CREATE TABLE notes (body TEXT NOT NULL)");
        _manager = new DbTransactionManager(() => _connection);
        _service = new NoteService(_manager);
    }

    [Fact]
    public async Task Commits_and_returns_the_value()
    {
        Assert.Equal(1, await _service.AddAsync("a", default));
        Assert.Equal(2, await _service.AddValueAsync("b"));
        Assert.Equal(3, _service.Add("c"));
        _service.Clear();
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Rolls_back_when_the_body_throws()
    {
        await Assert.ThrowsAsync<FormatException>(() => _service.FailAsync(new FormatException()));
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Commits_before_rethrowing_exceptions_in_NoRollbackFor()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.FailAsync(new ArgumentNullException()));
        Assert.Equal(1, Count());
        await Assert.ThrowsAsync<TimeoutException>(() => _service.FailAsync(new TimeoutException()));
        Assert.Equal(2, Count());
    }

    [Fact]
    public async Task Calls_inside_the_class_join_and_roll_back_together()
    {
        await Assert.ThrowsAsync<FormatException>(() => _service.AddThenFailAsync());
        Assert.Equal(0, Count());
    }

    [Fact]
    public void Passes_ref_out_generic_and_colliding_parameters()
    {
        var total = 1;
        Assert.Equal("x", _service.Complex<string>("x", ref total, out var length, 5, 6));
        Assert.Equal(2, total);
        Assert.Equal(2, length);
    }

    [Fact]
    public void Chooses_the_named_manager()
    {
        using var other = new SqliteConnection("Data Source=:memory:");
        other.Open();
        other.Execute("CREATE TABLE notes (body TEXT NOT NULL)");
        new TwoDatabases.Service<int>(_manager, new DbTransactionManager(() => other)).Run();
        Assert.Equal(0, Count());
        Assert.Equal(1, other.ExecuteScalar<long>("SELECT COUNT(*) FROM notes"));
    }

    private long Count() => _connection.ExecuteScalar<long>("SELECT COUNT(*) FROM notes");
}

public partial class NoteService(DbTransactionManager transactions)
{
    [NullcoTransactional]
    public partial Task<int> AddAsync(string body, CancellationToken cancellationToken = default);

    private async Task<int> AddCoreAsync(string body, CancellationToken cancellationToken)
    {
        await transactions.Connection.ExecuteAsync("INSERT INTO notes VALUES (@body)", new { body });
        return await transactions.Connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM notes");
    }

    [NullcoTransactional(IsolationLevel = IsolationLevel.Serializable)]
    internal partial ValueTask<int> AddValueAsync(string body);

    private async ValueTask<int> AddValueCoreAsync(string body) => await AddAsync(body);

    [NullcoTransactional(Propagation = Propagation.Nested)]
    public partial int Add(string body);

    private int AddCore(string body)
    {
        transactions.Connection.Execute("INSERT INTO notes VALUES (@body)", new { body });
        return transactions.Connection.ExecuteScalar<int>("SELECT COUNT(*) FROM notes");
    }

    [NullcoTransactional]
    public partial void Clear();

    private void ClearCore() => transactions.Connection.Execute("DELETE FROM notes");

    [NullcoTransactional(NoRollbackFor = [typeof(ArgumentException), typeof(ArgumentNullException), typeof(TimeoutException)])]
    public partial Task<bool> FailAsync(Exception exception);

    private async Task<bool> FailCoreAsync(Exception exception)
    {
        await AddAsync("x");
        throw exception;
    }

    [NullcoTransactional]
    public partial Task AddThenFailAsync();

    private async Task AddThenFailCoreAsync()
    {
        await AddAsync("a");
        await FailAsync(new FormatException());
    }

    [NullcoTransactional(NoRollbackFor = [typeof(TimeoutException)])]
    public partial T Complex<T>(T result, ref int transaction, out int @class, params int[] exception) where T : class, IComparable<T>;

    private T ComplexCore<T>(T result, ref int transaction, out int @class, params int[] exception) where T : class, IComparable<T>
    {
        transaction++;
        @class = exception.Length;
        return result;
    }
}

public abstract class ServiceBase(DbTransactionManager main)
{
    protected DbTransactionManager Main { get; } = main;
}

public static partial class TwoDatabases
{
    public sealed partial class Service<TKey>(DbTransactionManager main, DbTransactionManager reporting) : ServiceBase(main)
    {
        private readonly DbTransactionManager _reporting = reporting;

        [NullcoTransactional(On = nameof(_reporting))]
        public partial void Run();

        private void RunCore() => _reporting.Connection.Execute("INSERT INTO notes VALUES ('r')");
    }
}
