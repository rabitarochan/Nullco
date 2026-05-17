using global::Nullco.Abstractions;

namespace Nullco.Tests;

/// <summary>
/// v3.3 PR#17 H-11: Nullco.Abstractions に追加された OpenTelemetry / Metrics 用 public static 群の構造テスト。
/// 生成コードからの参照名 (Source / Meter / 各 Counter / Histogram) と Meter / ActivitySource の "Nullco" 命名を固定する。
/// </summary>
public class AbstractionsObservabilityTests
{
    [Fact]
    public void NullcoActivity_Source_is_named_Nullco()
    {
        Assert.Equal("Nullco", NullcoActivity.SourceName);
        Assert.NotNull(NullcoActivity.Source);
        Assert.Equal("Nullco", NullcoActivity.Source.Name);
    }

    [Fact]
    public void NullcoMetrics_Meter_is_named_Nullco_with_version()
    {
        Assert.Equal("Nullco", NullcoMetrics.MeterName);
        Assert.NotNull(NullcoMetrics.Meter);
        Assert.Equal("Nullco", NullcoMetrics.Meter.Name);
        Assert.Equal(NullcoMetrics.MeterVersion, NullcoMetrics.Meter.Version);
    }

    [Fact]
    public void NullcoMetrics_QueriesTotal_is_long_counter_with_expected_name()
    {
        Assert.NotNull(NullcoMetrics.QueriesTotal);
        Assert.Equal("nullco.queries.total", NullcoMetrics.QueriesTotal.Name);
        Assert.Equal("queries", NullcoMetrics.QueriesTotal.Unit);
    }

    [Fact]
    public void NullcoMetrics_QueryDuration_is_double_histogram_with_expected_name_and_ms_unit()
    {
        Assert.NotNull(NullcoMetrics.QueryDuration);
        Assert.Equal("nullco.query.duration", NullcoMetrics.QueryDuration.Name);
        Assert.Equal("ms", NullcoMetrics.QueryDuration.Unit);
    }

    [Fact]
    public void NullcoMetrics_QueriesErrors_is_long_counter_with_expected_name()
    {
        Assert.NotNull(NullcoMetrics.QueriesErrors);
        Assert.Equal("nullco.queries.errors", NullcoMetrics.QueriesErrors.Name);
        Assert.Equal("errors", NullcoMetrics.QueriesErrors.Unit);
    }
}
