using FactoryApp.Web.Services;

namespace FactoryApp.Web.Tests;

public class PhaseStatsTests
{
    public static TheoryData<long[], double?, double?> MedianAndP90Cases() => new()
    {
        { Array.Empty<long>(), null, null },
        { new long[] { 10 }, 10, 10 },
        { new long[] { 10, 20 }, 15, 19 },
        { new long[] { 10, 20, 30, 40 }, 25, 37 },
        { new long[] { 10, 20, 30, 40, 50 }, 30, 46 },
    };

    [Theory]
    [MemberData(nameof(MedianAndP90Cases))]
    public void Median_and_p90_interpolate_between_timed_samples(long[] durations, double? median, double? p90)
    {
        var stats = DurationStats.From(durations.Select(Sample));

        Assert.Equal(median, Round(stats.MedianMs));
        Assert.Equal(p90, Round(stats.P90Ms));
    }

    [Fact]
    public void From_excludes_untimed_samples()
    {
        var stats = DurationStats.From(new long[] { 0, 100, 300 }.Select(Sample));

        Assert.Equal(2, stats.TimedCount);
        Assert.Equal(1, stats.UntimedCount);
        Assert.Equal(200.0, Round(stats.MedianMs));
        Assert.Equal(280.0, Round(stats.P90Ms));
    }

    private static PhaseSample Sample(long durationMs) =>
        new(AnalyticsPhase.TestRun, Guid.Empty, DateTime.MinValue, durationMs, durationMs > 0);

    private static double? Round(double? value) => value is null ? null : Math.Round(value.Value, 6);
}
