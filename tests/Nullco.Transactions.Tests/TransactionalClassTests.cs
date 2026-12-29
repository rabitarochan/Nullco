using System.Data.Common;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Nullco.Transactions.Tests;

/// <summary>生成したコードを DI に登録し、 実行して確かめる。</summary>
public sealed class TransactionalClassTests : IAsyncLifetime
{
    private readonly DbConnection _connection = new SqliteConnection("Data Source=:memory:");
    private ServiceProvider _provider = null!;
    private AsyncServiceScope _scope;

    private INoteService Service => _scope.ServiceProvider.GetRequiredService<INoteService>();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await _connection.ExecuteAsync("CREATE TABLE notes (body TEXT NOT NULL)");
        var services = new ServiceCollection();
        services.AddScoped(_ => new DbTransactionManager(() => _connection));
        services.AddTransactionalNoteService();
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        _scope = _provider.CreateAsyncScope();
    }

    public async Task DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _provider.DisposeAsync();
    }

    [Fact]
    public async Task Commits_and_returns_the_value()
    {
        Assert.Equal(1, await Service.AddAsync("a"));
        Assert.Equal(2, await Service.AddValueAsync("b"));
        Assert.Equal(3, Service.Add("c"));
        Service.Clear();
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Rolls_back_when_the_method_throws()
    {
        await Assert.ThrowsAsync<FormatException>(() => Service.FailAsync(new FormatException()));
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task Commits_before_rethrowing_exceptions_in_NoRollbackFor()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => Service.FailAsync(new ArgumentNullException()));
        Assert.Equal(1, Count());
        await Assert.ThrowsAsync<TimeoutException>(() => Service.FailAsync(new TimeoutException()));
        Assert.Equal(2, Count());
    }

    [Fact]
    public void Methods_without_the_attribute_run_without_a_transaction()
    {
        Assert.False(Service.IsInTransaction());
        Assert.True(Service.IsInTransactionWithAttribute());
    }

    [Fact]
    public async Task Transaction_covers_transactional_methods_reached_through_a_method_without_the_attribute()
    {
        await Assert.ThrowsAsync<FormatException>(Service.ThroughHelperAsync);
        Assert.Equal(0, Count());
    }

    [Fact]
    public async Task RunAsync_starts_a_savepoint_inside_the_class()
    {
        await Service.KeepOuterAsync();
        Assert.Equal(1, Count());
    }

    [Fact]
    public void Forwards_the_other_members()
    {
        var total = 1;
        Assert.Equal("x", Service.Complex<string>("x", ref total, out var length, 5, 6));
        Assert.Equal((2, 2), (total, length));
        Assert.Null(Service.Nullable<string>(null));

        var changes = 0;
        void OnChanged(object? sender, EventArgs e) => changes++;
        Service.Changed += OnChanged;
        Service.Name = "n";
        Service.Changed -= OnChanged;
        Service.Name = "m";
        Assert.Equal((1, "m", 7, "explicit", "default"), (changes, Service.Name, Service[6], Service.Explicit(), Service.Default()));
    }

    [Fact]
    public async Task Container_disposes_the_wrapped_class()
    {
        var service = Service;
        await _scope.DisposeAsync();
        Assert.Equal("disposed", service.Name);
    }

    private long Count() => _connection.ExecuteScalar<long>("SELECT COUNT(*) FROM notes");
}

public interface INoteReader
{
    bool IsInTransaction();
}

public interface INoteService : INoteReader
{
    event EventHandler? Changed;

    string Name { get; set; }

    int this[int index] { get; }

    Task<int> AddAsync(string body, CancellationToken cancellationToken = default);

    ValueTask<int> AddValueAsync(string body);

    int Add(string body);

    void Clear();

    Task<bool> FailAsync(Exception exception);

    bool IsInTransactionWithAttribute();

    Task ThroughHelperAsync();

    Task KeepOuterAsync();

    T Complex<T>(T result, ref int transaction, out int @class, params int[] _inner) where T : class, IComparable<T>;

    T? Nullable<T>(T? value);

    string Explicit();

    string Default() => "default";
}

public sealed class NoteService(DbTransactionManager transactions) : INoteService, IDisposable
{
    private string _name = "";

    public event EventHandler? Changed;

    public string Name
    {
        get => _name;
        set
        {
            _name = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public int this[int index] => index + 1;

    [NullcoTransactional]
    public async Task<int> AddAsync(string body, CancellationToken cancellationToken = default)
    {
        await transactions.Connection.ExecuteAsync("INSERT INTO notes VALUES (@body)", new { body });
        return await transactions.Connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM notes");
    }

    [NullcoTransactional]
    public async ValueTask<int> AddValueAsync(string body) => await AddAsync(body);

    [NullcoTransactional]
    public int Add(string body)
    {
        transactions.Connection.Execute("INSERT INTO notes VALUES (@body)", new { body });
        return transactions.Connection.ExecuteScalar<int>("SELECT COUNT(*) FROM notes");
    }

    [NullcoTransactional]
    public void Clear() => transactions.Connection.Execute("DELETE FROM notes");

    [NullcoTransactional(NoRollbackFor = [typeof(ArgumentException), typeof(ArgumentNullException), typeof(TimeoutException)])]
    public async Task<bool> FailAsync(Exception exception)
    {
        await AddAsync("x");
        throw exception;
    }

    public bool IsInTransaction()
    {
        try
        {
            using var scope = transactions.Begin(Propagation.Mandatory);
            scope.Commit();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    [NullcoTransactional]
    public bool IsInTransactionWithAttribute() => IsInTransaction();

    [NullcoTransactional]
    public async Task ThroughHelperAsync()
    {
        await HelperAsync();
        throw new FormatException();
    }

    private Task HelperAsync() => AddAsync("a");

    [NullcoTransactional]
    public async Task KeepOuterAsync()
    {
        await AddAsync("kept");
        await Assert.ThrowsAsync<FormatException>(() => transactions.RunAsync(() => FailAsync(new FormatException()), Propagation.Nested));
    }

    [NullcoTransactional(NoRollbackFor = [typeof(TimeoutException)])]
    public T Complex<T>(T result, ref int transaction, out int @class, params int[] _inner) where T : class, IComparable<T>
    {
        transaction++;
        @class = _inner.Length;
        return result;
    }

    [NullcoTransactional]
    public T? Nullable<T>(T? value) => value;

    string INoteService.Explicit() => "explicit";

    public void Dispose() => _name = "disposed";
}
