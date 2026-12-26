using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Nullco.Abstractions;

namespace Nullco.Tests;

/// <summary>生成コードの計測が残す Activity、 metrics、 log の内容。</summary>
public class NullcoQueryScopeTests
{
    // 並列に走る他の test の計測と混ざらないよう、 repository 名で見分ける
    private readonly string _repository = "Repo" + Guid.NewGuid().ToString("N");

    private (List<Activity> Activities, List<(string Name, double Value)> Measurements) Record(Action body)
    {
        var activities = new List<Activity>();
        var measurements = new List<(string, double)>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == NullcoActivity.SourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => { if (a.OperationName.StartsWith(_repository, StringComparison.Ordinal)) activities.Add(a); },
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener
        {
            InstrumentPublished = static (instrument, listener) => { if (instrument.Meter.Name == NullcoMetrics.MeterName) listener.EnableMeasurementEvents(instrument); },
        };
        void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "repo" && Equals(tag.Value, _repository)) measurements.Add((instrument.Name, value));
            }
        }
        meterListener.SetMeasurementEventCallback<long>((i, v, tags, _) => Add(i, v, tags));
        meterListener.SetMeasurementEventCallback<double>((i, v, tags, _) => Add(i, v, tags));
        meterListener.Start();
        body();
        return (activities, measurements);
    }

    [Fact]
    public void Success_records_tags_duration_and_total()
    {
        var (activities, measurements) = Record(() =>
        {
            using var scope = NullcoQueryScope.Start(_repository, "FindAll", "sqlite", "SELECT");
            scope.SetStatement("SELECT 1");
            scope.SetRowCount(3);
            scope.SetPageTotal(10);
            scope.SetRowsAffected(2);
        });

        var activity = Assert.Single(activities);
        Assert.Equal(_repository + ".FindAll", activity.OperationName);
        Assert.Equal("sqlite", activity.GetTagItem("db.system"));
        Assert.Equal("SELECT", activity.GetTagItem("db.operation"));
        Assert.Equal("SELECT 1", activity.GetTagItem("db.statement"));
        Assert.Equal("FindAll", activity.GetTagItem("nullco.method"));
        Assert.Equal(3L, activity.GetTagItem("nullco.row.count"));
        Assert.Equal(10, activity.GetTagItem("nullco.page.total"));
        Assert.Equal(2, activity.GetTagItem("nullco.rows.affected"));
        Assert.IsType<double>(activity.GetTagItem("nullco.elapsed.ms"));
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.Equal(new[] { "nullco.query.duration", "nullco.queries.total" }, measurements.Select(m => m.Name));
    }

    [Fact]
    public void Failure_records_the_error_and_no_duration()
    {
        var logger = new ListLogger();
        var (activities, measurements) = Record(() =>
        {
            using var scope = NullcoQueryScope.Start(_repository, "Delete", "sqlite", "DELETE", logger, 1);
            scope.Fail(new InvalidOperationException("broken"));
        });

        var activity = Assert.Single(activities);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal("broken", activity.StatusDescription);
        Assert.Equal(true, activity.GetTagItem("error"));
        Assert.Equal(new[] { "nullco.queries.errors" }, measurements.Select(m => m.Name));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void Logger_receives_the_elapsed_time_once()
    {
        var logger = new ListLogger();
        Record(() =>
        {
            var scope = NullcoQueryScope.Start(_repository, "Count", "sqlite", "SELECT", logger, 7);
            scope.Dispose();
            scope.Dispose();
        });

        var (level, eventId, message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Debug, level);
        Assert.Equal(7, eventId.Id);
        Assert.Equal("__NullcoLog_Count", eventId.Name);
        Assert.Matches("^Nullco " + _repository + @"\.Count: [\d.,]+ms$", message);
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, eventId, formatter(state, exception)));
    }
}
