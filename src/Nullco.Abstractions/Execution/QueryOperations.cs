using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Nullco.Abstractions;

/// <summary><see cref="AggregateQuery"/> の実行。 集約そのものと projection で共有する。</summary>
/// <typeparam name="TResult">1 行 (または 1 集約) に対応する結果の型。</typeparam>
public abstract class QueryOperations<TResult>
{
    private readonly OperationSettings _settings;

    private protected QueryOperations(OperationSettings settings, RelationalDialect dialect)
    {
        _settings = settings;
        Dialect = dialect;
    }

    private protected RelationalDialect Dialect { get; }

    private protected AggregateContext Context => _settings.Context;

    private protected OperationSettings Settings => _settings;

    /// <summary>条件に合う全件。</summary>
    public List<TResult> FindList(AggregateQuery query)
        => Sync(FindListCore(query, isAsync: false, default));

    public Task<List<TResult>> FindListAsync(AggregateQuery query, CancellationToken cancellationToken = default)
        => FindListCore(query, isAsync: true, cancellationToken).AsTask();

    /// <summary>最大 1 件。 複数件が見つかると <see cref="IncorrectResultSizeException"/>。</summary>
    public TResult? FindOne(AggregateQuery query)
        => Sync(FindOneCore(query, isAsync: false, default));

    public Task<TResult?> FindOneAsync(AggregateQuery query, CancellationToken cancellationToken = default)
        => FindOneCore(query, isAsync: true, cancellationToken).AsTask();

    /// <summary>先頭の 1 件。 無ければ <c>null</c>。</summary>
    public TResult? FindFirst(AggregateQuery query)
        => Sync(FindFirstCore(query, isAsync: false, default));

    public Task<TResult?> FindFirstAsync(AggregateQuery query, CancellationToken cancellationToken = default)
        => FindFirstCore(query, isAsync: true, cancellationToken).AsTask();

    /// <summary>総件数つきのページ。 <paramref name="page"/> のソートは query のソートの後ろに付く。</summary>
    public Page<TResult> FindPage(AggregateQuery query, PageRequest page)
        => Sync(FindPageCore(query, page, isAsync: false, default));

    public Task<Page<TResult>> FindPageAsync(AggregateQuery query, PageRequest page, CancellationToken cancellationToken = default)
        => FindPageCore(query, page, isAsync: true, cancellationToken).AsTask();

    /// <summary>総件数を数えないページ。</summary>
    public Slice<TResult> FindSlice(AggregateQuery query, PageRequest page)
        => Sync(FindSliceCore(query, page, isAsync: false, default));

    public Task<Slice<TResult>> FindSliceAsync(AggregateQuery query, PageRequest page, CancellationToken cancellationToken = default)
        => FindSliceCore(query, page, isAsync: true, cancellationToken).AsTask();

    /// <summary>
    /// 逐次読み出し。 列挙中は connection を占有するため、 他の query と並行に使わないこと。
    /// 関連を持つ集約は子の読み込みに同じ connection を使うため、 全件を読み込んでから列挙する。
    /// </summary>
    public async IAsyncEnumerable<TResult> StreamAsync(AggregateQuery query, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (RowReader is null)
        {
            foreach (var item in await FindListAsync(query, cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
            yield break;
        }

        var connection = _settings.Connection();
        using var activity = StartActivity(nameof(StreamAsync));
        try
        {
            await OpenAsync(connection, isAsync: true, cancellationToken).ConfigureAwait(false);
            var session = new DbSession(connection, isAsync: true, Dialect, SqlActivity(activity), cancellationToken);
            using var command = session.CreateCommand(BuildQuery(session, query));
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var read = RowReader(reader);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    yield return read(reader);
                }
            }
            finally
            {
                await session.CloseAsync(reader).ConfigureAwait(false);
            }
        }
        finally
        {
            if (_settings.OwnsConnection) connection.Dispose();
        }
    }

    /// <summary>1 行ずつ独立に読める場合の reader。 子の読み込みが必要なら <c>null</c>。</summary>
    private protected abstract Func<DbDataReader, Func<DbDataReader, TResult>>? RowReader { get; }

    private protected abstract SqlText BuildQuery(DbSession session, AggregateQuery query);

    private protected abstract ValueTask<List<TResult>> LoadAsync(DbSession session, AggregateQuery query);

    private protected abstract ValueTask<long> CountAsync(DbSession session, AggregateQuery query);

    private protected ValueTask<List<TResult>> FindListCore(AggregateQuery query, bool isAsync, CancellationToken ct, [CallerMemberName] string operation = "")
        => RunAsync(operation, isAsync, transactional: false, ct, s => LoadAsync(s, query));

    private ValueTask<TResult?> FindOneCore(AggregateQuery query, bool isAsync, CancellationToken ct)
        => RunAsync(nameof(FindOne), isAsync, transactional: false, ct, async s =>
        {
            var bounded = query.Limit is null or > 2 ? query.Take(2) : query;
            var items = await LoadAsync(s, bounded).ConfigureAwait(false);
            return items.Count switch
            {
                0 => default,
                1 => items[0],
                _ => throw new IncorrectResultSizeException($"Expected at most one '{typeof(TResult).Name}' but the query returned more."),
            };
        });

    private ValueTask<TResult?> FindFirstCore(AggregateQuery query, bool isAsync, CancellationToken ct)
        => RunAsync(nameof(FindFirst), isAsync, transactional: false, ct, async s =>
        {
            var items = await LoadAsync(s, query.Take(1)).ConfigureAwait(false);
            return items.Count == 0 ? default : items[0];
        });

    private ValueTask<Page<TResult>> FindPageCore(AggregateQuery query, PageRequest page, bool isAsync, CancellationToken ct)
        => RunAsync(nameof(FindPage), isAsync, transactional: false, ct, async s =>
        {
            var items = await LoadAsync(s, Paged(query, page, page.PageSize)).ConfigureAwait(false);
            // 端数のあるページは最終ページなので、 COUNT を発行しなくても総件数が決まる
            var total = items.Count > 0 && items.Count < page.PageSize
                ? page.Offset + items.Count
                : await CountAsync(s, query).ConfigureAwait(false);
            return new Page<TResult>(items, checked((int)total), page.PageSize, page.PageIndex);
        });

    private ValueTask<Slice<TResult>> FindSliceCore(AggregateQuery query, PageRequest page, bool isAsync, CancellationToken ct)
        => RunAsync(nameof(FindSlice), isAsync, transactional: false, ct, async s =>
        {
            var items = await LoadAsync(s, Paged(query, page, page.PageSize + 1)).ConfigureAwait(false);
            var hasNext = items.Count > page.PageSize;
            if (hasNext)
            {
                items.RemoveAt(items.Count - 1);
            }
            return new Slice<TResult>(items, page.PageIndex, page.PageSize, hasNext);
        });

    private static AggregateQuery Paged(AggregateQuery query, PageRequest page, int limit)
        => query.OrderBy(page.Sort).Skip(page.Offset).Take(limit);

    /// <summary>connection の確保、 transaction、 観測をまとめて行う。</summary>
    private protected async ValueTask<TOut> RunAsync<TOut>(
        string operation,
        bool isAsync,
        bool transactional,
        CancellationToken ct,
        Func<DbSession, ValueTask<TOut>> body)
    {
        ct.ThrowIfCancellationRequested();
        var connection = _settings.Connection();
        using var activity = StartActivity(operation);
        var stopwatch = Stopwatch.StartNew();
        var session = new DbSession(connection, isAsync, Dialect, SqlActivity(activity), ct);
        try
        {
            await OpenAsync(connection, isAsync, ct).ConfigureAwait(false);
            TOut result;
            if (transactional)
            {
                using var transaction = NullcoTransaction.Begin(connection);
                result = await body(session).ConfigureAwait(false);
                transaction.Commit();
            }
            else
            {
                result = await body(session).ConfigureAwait(false);
            }
            session.Complete();
            RecordSuccess(operation, stopwatch.Elapsed.TotalMilliseconds, activity);
            return result;
        }
        catch (Exception ex)
        {
            session.Undo();
            RecordFailure(operation, ex, activity);
            throw;
        }
        finally
        {
            if (_settings.OwnsConnection) connection.Dispose();
        }
    }

    private protected static TOut Sync<TOut>(ValueTask<TOut> task)
    {
        Debug.Assert(task.IsCompleted, "Synchronous operations must not yield.");
        return task.GetAwaiter().GetResult();
    }

    private static async ValueTask OpenAsync(DbConnection connection, bool isAsync, CancellationToken ct)
    {
        if (connection.State == ConnectionState.Open)
        {
            return;
        }
        if (isAsync)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }
        else
        {
            connection.Open();
        }
    }

    private Activity? StartActivity(string operation)
    {
        if (!_settings.EmitObservability)
        {
            return null;
        }
        var activity = NullcoActivity.Source.StartActivity(_settings.RepositoryName + "." + operation);
        activity?.SetTag("db.system", Dialect.SystemName);
        activity?.SetTag("nullco.method", operation);
        return activity;
    }

    private Activity? SqlActivity(Activity? activity) => _settings.EmitSqlInActivity ? activity : null;

    private void RecordSuccess(string operation, double elapsedMs, Activity? activity)
    {
        if (!_settings.EmitObservability)
        {
            return;
        }
        activity?.SetTag("nullco.elapsed.ms", elapsedMs);
        var tags = MetricTags(operation);
        NullcoMetrics.QueryDuration.Record(elapsedMs, tags);
        NullcoMetrics.QueriesTotal.Add(1, tags);
        _settings.Logger?.LogDebug("Nullco {Repo}.{Method}: {ElapsedMs:F1}ms", _settings.RepositoryName, operation, elapsedMs);
    }

    private void RecordFailure(string operation, Exception exception, Activity? activity)
    {
        if (!_settings.EmitObservability)
        {
            return;
        }
        activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity?.SetTag("error", true);
        NullcoMetrics.QueriesErrors.Add(1, MetricTags(operation));
    }

    private KeyValuePair<string, object?>[] MetricTags(string operation) => new KeyValuePair<string, object?>[]
    {
        new("dialect", Dialect.SystemName),
        new("repo", _settings.RepositoryName),
        new("method", operation),
    };
}
