namespace FactoryApp.Web.Services;

public static class Percentiles
{
    public static double? Interpolate(IReadOnlyList<long> sortedAscending, double fraction)
    {
        if (sortedAscending.Count == 0)
        {
            return null;
        }

        var rank = fraction * (sortedAscending.Count - 1);
        var lo = (int)Math.Floor(rank);
        var hi = (int)Math.Ceiling(rank);
        return sortedAscending[lo] + (sortedAscending[hi] - sortedAscending[lo]) * (rank - lo);
    }
}

public sealed record DurationStats(int TimedCount, int UntimedCount, double? MedianMs, double? P90Ms)
{
    public static DurationStats From(IEnumerable<PhaseSample> samples)
    {
        var all = samples.ToList();
        var timed = all.Where(s => s.Timed).Select(s => s.DurationMs).Order().ToList();
        return new DurationStats(
            timed.Count,
            all.Count - timed.Count,
            Percentiles.Interpolate(timed, 0.5),
            Percentiles.Interpolate(timed, 0.9));
    }
}

public sealed record WipStats(int Count, TimeSpan? OldestAge);

public sealed record PhaseStats(
    DurationStats RunningDurations,
    DurationStats TestRunDurations,
    int TestedBuilds,
    int FirstPassBuilds,
    WipStats PendingWip,
    WipStats RunningWip)
{
    public double? FirstPassYield => TestedBuilds == 0 ? null : (double)FirstPassBuilds / TestedBuilds;
}
