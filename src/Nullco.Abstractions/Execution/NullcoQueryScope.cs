using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Nullco.Abstractions;

/// <summary>
/// 生成された query method 1 回分の計測。 <c>Start</c> で Activity と時間計測を始め、 <see cref="Dispose"/> で
/// 時間、 件数、 log を記録する。 生成コードに計測の手順を並べず、 SQL の実行だけを読めるようにするための型。
/// </summary>
public sealed class NullcoQueryScope : IDisposable
{
    private readonly Activity? _activity;
    private readonly KeyValuePair<string, object?>[] _metricTags;
    private readonly long _startedAt = Stopwatch.GetTimestamp();
    private readonly string _repository;
    private readonly string _method;
    private readonly ILogger? _logger;
    private readonly int _eventId;
    private bool _hasFailed;
    private bool _isDisposed;

    private NullcoQueryScope(string repository, string method, string dialect, string operation, ILogger? logger, int eventId)
    {
        _repository = repository;
        _method = method;
        _logger = logger;
        _eventId = eventId;
        _metricTags =
        [
            new KeyValuePair<string, object?>("dialect", dialect),
            new KeyValuePair<string, object?>("repo", repository),
            new KeyValuePair<string, object?>("method", method),
        ];
        _activity = NullcoActivity.Source.StartActivity(repository.Length == 0 ? method : repository + "." + method);
        _activity?.SetTag("db.system", dialect);
        _activity?.SetTag("db.operation", operation);
        _activity?.SetTag("nullco.method", method);
    }

    /// <summary>計測を始める。</summary>
    /// <param name="repository">repository の class 名。</param>
    /// <param name="method">query method の名前。</param>
    /// <param name="dialect">OpenTelemetry の <c>db.system</c> に入れる DB の名前。</param>
    /// <param name="operation">SQL の種類 (<c>SELECT</c> など)。</param>
    public static NullcoQueryScope Start(string repository, string method, string dialect, string operation)
        => new(repository, method, dialect, operation, null, 0);

    /// <summary>計測を始め、 終わったときに <paramref name="logger"/> へ所要時間を出す。</summary>
    /// <inheritdoc cref="Start(string, string, string, string)"/>
    /// <param name="logger"><c>[NullcoLogger]</c> の logger。</param>
    /// <param name="eventId">log の event id。</param>
    public static NullcoQueryScope Start(string repository, string method, string dialect, string operation, ILogger? logger, int eventId)
        => new(repository, method, dialect, operation, logger, eventId);

    /// <summary>実行する SQL を記録する。</summary>
    public void SetStatement(string sql) => _activity?.SetTag("db.statement", sql);

    /// <summary>読み取った行数を記録する。</summary>
    public void SetRowCount(long count) => _activity?.SetTag("nullco.row.count", count);

    /// <summary>変更した行数を記録する。</summary>
    public void SetRowsAffected(int count) => _activity?.SetTag("nullco.rows.affected", count);

    /// <summary>ページングの総件数を記録する。</summary>
    public void SetPageTotal(int total) => _activity?.SetTag("nullco.page.total", total);

    /// <summary>例外で終わったことを記録する。 例外は呼び出し側が投げ直す。</summary>
    public void Fail(Exception exception)
    {
        _hasFailed = true;
        _activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
        _activity?.SetTag("error", true);
        NullcoMetrics.QueriesErrors.Add(1, _metricTags);
    }

    /// <summary>計測を終える。</summary>
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        var elapsed = (Stopwatch.GetTimestamp() - _startedAt) * 1000d / Stopwatch.Frequency;
        _activity?.SetTag("nullco.elapsed.ms", elapsed);
        if (!_hasFailed)
        {
            NullcoMetrics.QueryDuration.Record(elapsed, _metricTags);
            NullcoMetrics.QueriesTotal.Add(1, _metricTags);
            if (_logger is not null && _logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(new EventId(_eventId, "__NullcoLog_" + _method), "Nullco {Repo}.{Method}: {ElapsedMs:F1}ms", _repository, _method, elapsed);
            }
        }
        _activity?.Dispose();
    }
}
