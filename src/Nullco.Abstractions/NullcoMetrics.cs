namespace Nullco.Abstractions;

/// <summary>
/// v3.3 PR#17 H-11: 生成された Repository 経路から共通で使う Meter / Counter / Histogram。
/// OpenTelemetry の <c>AddMeter("Nullco")</c> で購読できる。
/// </summary>
public static class NullcoMetrics
{
    /// <summary>
    /// 生成 Repository が共通で使う Meter 名 ("Nullco")。
    /// </summary>
    public const string MeterName = "Nullco";

    /// <summary>
    /// Meter のバージョン。 NuGet パッケージ バージョン更新時に揃える。
    /// </summary>
    public const string MeterVersion = "1.0.0";

    /// <summary>
    /// 生成コードが参照する単一の Meter インスタンス。
    /// </summary>
    public static readonly global::System.Diagnostics.Metrics.Meter Meter = new(MeterName, MeterVersion);

    /// <summary>
    /// 累計クエリ実行件数 ("nullco.queries.total")。 タグ: dialect, repo, method。
    /// </summary>
    public static readonly global::System.Diagnostics.Metrics.Counter<long> QueriesTotal =
        Meter.CreateCounter<long>("nullco.queries.total", "queries", "Total number of queries executed");

    /// <summary>
    /// クエリ実行時間 ("nullco.query.duration", 単位 ms)。 タグ: dialect, repo, method。
    /// </summary>
    public static readonly global::System.Diagnostics.Metrics.Histogram<double> QueryDuration =
        Meter.CreateHistogram<double>("nullco.query.duration", "ms", "Query duration in milliseconds");

    /// <summary>
    /// 例外で終わったクエリ件数 ("nullco.queries.errors")。 タグ: dialect, repo, method。
    /// </summary>
    public static readonly global::System.Diagnostics.Metrics.Counter<long> QueriesErrors =
        Meter.CreateCounter<long>("nullco.queries.errors", "errors", "Total number of query errors");
}
