using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

/// <summary>
/// v3.3 PR#17 H-11: Sqlite 実 connection 上で 生成された Repository を呼び、
/// ActivitySource ("Nullco") に Activity が発火し、 db.system / db.operation 等のタグが
/// 正しく設定されているか、 Meter に metric が出るかの end-to-end 検証。
/// </summary>
public class ObservabilityEndToEndTests
{
    private static async Task<SqliteConnection> OpenSeededAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL);";
            await ddl.ExecuteNonQueryAsync();
        }
        await using (var seed = conn.CreateCommand())
        {
            seed.CommandText = "INSERT INTO users (id, name, email) VALUES (1, 'alice', 'a@e'), (2, 'bob', NULL);";
            await seed.ExecuteNonQueryAsync();
        }
        return conn;
    }

    [Fact]
    public async Task Activity_is_emitted_with_expected_tags_for_scalar_query()
    {
        // ActivityListener callbacks fire from arbitrary threads (xunit 並列実行下では他テストの Nullco activity も
        // 同じ listener に届く)。 List<T>.Add は thread-unsafe なので ConcurrentBag を使う。
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = src => src.Name == "Nullco",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => activities.Add(a),
        };
        ActivitySource.AddActivityListener(listener);

        await using var conn = await OpenSeededAsync();
        var repo = new UserRepository(conn);

        var count = repo.Count();

        Assert.Equal(2, count);
        Assert.NotEmpty(activities);
        var countActivity = activities.FirstOrDefault(a => a.OperationName == "UserRepository.Count");
        Assert.NotNull(countActivity);

        // タグ確認 (OpenTelemetry semantic conventions に従う)
        // UserRepository は [NullcoDialect] 未指定なので default dialect (= "other") になる。 sqlite で
        // 実装したい場合は [NullcoDialect("Sqlite")] か MSBuild NullcoDialect=Sqlite。
        Assert.Equal("other", countActivity!.GetTagItem("db.system"));
        Assert.Equal("SELECT", countActivity.GetTagItem("db.operation"));
        Assert.Equal("Count", countActivity.GetTagItem("nullco.method"));
        Assert.Equal("SELECT COUNT(*) FROM users", countActivity.GetTagItem("db.statement"));
        var elapsedTag = countActivity.GetTagItem("nullco.elapsed.ms");
        Assert.NotNull(elapsedTag);
    }

    [Fact]
    public async Task Activity_db_system_tag_is_sqlite_when_NullcoDialect_attribute_is_set()
    {
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = src => src.Name == "Nullco",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => activities.Add(a),
        };
        ActivitySource.AddActivityListener(listener);

        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = "CREATE TABLE typed_entities (id INTEGER PRIMARY KEY, status INTEGER NOT NULL, external_id TEXT NOT NULL, date_of_birth TEXT NOT NULL, start_time TEXT NOT NULL, created_at TEXT NOT NULL, optional_status INTEGER NULL, optional_external_id TEXT NULL);";
            await ddl.ExecuteNonQueryAsync();
        }
        var repo = new TypedRepository(conn);

        _ = repo.All();

        var allActivity = activities.FirstOrDefault(a => a.OperationName == "TypedRepository.All");
        Assert.NotNull(allActivity);
        Assert.Equal("sqlite", allActivity!.GetTagItem("db.system"));
    }

    [Fact]
    public async Task Metrics_Histogram_records_query_duration_and_total_count()
    {
        // 並列他テストの Nullco Meter 発火と混ざるため ConcurrentBag を使う。
        // 単純な count assertion は他テストの干渉で増減し得るので、 自テストの delta を見る。
        var durationSamples = new System.Collections.Concurrent.ConcurrentBag<double>();
        var totalDeltas = new System.Collections.Concurrent.ConcurrentBag<long>();

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name != "Nullco") return;
            if (instrument.Name == "nullco.query.duration") listener.EnableMeasurementEvents(instrument);
            if (instrument.Name == "nullco.queries.total") listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, state) =>
        {
            if (instrument.Name == "nullco.query.duration") durationSamples.Add(measurement);
        });
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
        {
            if (instrument.Name == "nullco.queries.total") totalDeltas.Add(measurement);
        });
        meterListener.Start();

        await using var conn = await OpenSeededAsync();
        var repo = new UserRepository(conn);

        var beforeDur = durationSamples.Count;
        var beforeTot = totalDeltas.Count;

        repo.Count();
        repo.Delete(2); // 1 件削除 → ExecuteNonQuery

        // QueryDuration は 2 回 (各 method につき 1 サンプル) 以上記録される (他テストの並列発火で
        // 値が上振れする可能性はあるが、 自テスト寄与で必ず 2 以上 delta する想定)
        Assert.True(durationSamples.Count >= beforeDur + 2,
            $"expected >= 2 duration samples delta, got {durationSamples.Count - beforeDur}");
        // QueriesTotal は 2 回 += 1
        Assert.True(totalDeltas.Count >= beforeTot + 2,
            $"expected >= 2 total Add(1) deltas, got {totalDeltas.Count - beforeTot}");
        // 各 delta は 1 (snapshot copy で並列変更を回避)
        var snapshot = totalDeltas.ToArray();
        Assert.All(snapshot, delta => Assert.Equal(1L, delta));
    }
}
