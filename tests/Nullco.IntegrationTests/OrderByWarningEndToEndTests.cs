using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

[NullcoDialect("Sqlite")]
public partial class LoggedArticleRepository(DbConnection connection, ILogger logger)
{
    private readonly DbConnection _connection = connection;

    [NullcoLogger]
    private readonly ILogger _logger = logger;

    [NullcoQuery("SELECT * FROM articles ORDER BY {@orderBy}")]
    public partial List<Article> ListOrdered(string orderBy);

    [NullcoQuery("SELECT * FROM articles ORDER BY {@orderBy}")]
    public partial Page<Article> PageOrdered(string orderBy, int pageSize, int pageIndex);
}

/// <summary>実行時に決まる ORDER BY の文字列は、 列に対応しなければ logger に警告が出る。</summary>
public sealed class OrderByWarningEndToEndTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly RecordingLogger _logger = new();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var command = _connection.CreateCommand();
        command.CommandText = "CREATE TABLE articles (id INTEGER, title TEXT, status TEXT, category TEXT, hidden INTEGER)";
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public void Unknown_columns_and_expressions_are_logged()
    {
        var repository = new LoggedArticleRepository(_connection, _logger);
        repository.ListOrdered("id DESC, Title");
        Assert.Empty(_logger.Warnings);

        var input = new string("hidden DESC");
        repository.ListOrdered(input);
        Assert.Contains("'hidden'", Assert.Single(_logger.Warnings));

        _logger.Warnings.Clear();
        input = new string("(SELECT 1)");
        repository.PageOrdered(input, 10, 0);
        Assert.Contains("'(SELECT 1)'", Assert.Single(_logger.Warnings));
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
