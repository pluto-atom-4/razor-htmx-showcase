using System.Text.Json;
using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace FactoryApp.Web.Tests;

[Trait("Category", "Integration")]
public class AnalyticsServiceTests(SqlFixture sql) : IClassFixture<SqlFixture>
{
    private static readonly DateTime T0 = new(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);
    private const string Station = "TEST-BAY-1";
    private const string Operator = "op@example.com";

    [Fact]
    public async Task Running_samples_use_only_build_rows_leaving_running()
    {
        await ResetAsync();
        var build = NewBuild(BuildStatus.Complete, T0);
        await SeedAsync(build);
        await SeedAsync(
            HistoryRow(build.Id, "Build", "Started", "Pending", "Running", T0),
            HistoryRow(build.Id, "Build", "Completed", "Running", "Complete", T0.AddSeconds(2), started: T0, elapsedMs: 1500),
            HistoryRow(build.Id, "Build", "Failed", "Running", "Failed", T0.AddSeconds(6), elapsedMs: 700),
            HistoryRow(build.Id, "TestRun", "Completed", "Running", "Passed", T0.AddSeconds(3), elapsedMs: 0),
            HistoryRow(null, "Build", "Completed", "Running", "Complete", T0.AddSeconds(4), started: T0, elapsedMs: 900));

        var samples = OfPhase(await ReadSamplesAsync(), AnalyticsPhase.Running);

        Assert.Collection(samples,
            s =>
            {
                Assert.Equal(build.Id, s.BuildId);
                Assert.Equal(T0.AddSeconds(6), s.Start);
                Assert.Equal(700L, s.DurationMs);
            },
            s =>
            {
                Assert.Equal(build.Id, s.BuildId);
                Assert.Equal(T0, s.Start);
                Assert.Equal(1500L, s.DurationMs);
            });
    }

    [Fact]
    public async Task Test_runs_pair_by_testRunId_not_by_order()
    {
        await ResetAsync();
        var build = NewBuild(BuildStatus.Running, T0);
        await SeedAsync(build);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await SeedAsync(
            TestRunRow(build.Id, "Started", Snapshot(a), T0),
            TestRunRow(build.Id, "Started", Snapshot(b), T0.AddSeconds(1)),
            TestRunRow(build.Id, "Completed", Snapshot(b), T0.AddSeconds(2)),
            TestRunRow(build.Id, "Completed", Snapshot(a), T0.AddSeconds(5)));

        var samples = OfPhase(await ReadSamplesAsync(), AnalyticsPhase.TestRun);

        Assert.Equal(2, samples.Count);
        Assert.Contains(samples, s => s.Start == T0 && s.DurationMs == 5000L);
        Assert.Contains(samples, s => s.Start == T0.AddSeconds(1) && s.DurationMs == 1000L);
    }

    [Fact]
    public async Task Submitted_run_is_untimed()
    {
        await ResetAsync();
        var build = NewBuild(BuildStatus.Running, T0);
        await SeedAsync(build);

        await using (var ctx = CreateContext())
        {
            var result = await new BuildService(ctx, new FakeTime(T0))
                .SubmitTestRunAsync(build.Id, TestStatus.Passed, Station, Operator, null);
            Assert.Equal(TransitionOutcome.Applied, result.Outcome);
        }

        var sample = Assert.Single(OfPhase(await ReadSamplesAsync(), AnalyticsPhase.TestRun));
        Assert.Equal(build.Id, sample.BuildId);
        Assert.Equal(0L, sample.DurationMs);
        Assert.False(sample.Timed);
    }

    [Fact]
    public async Task Unpaired_and_malformed_rows_are_skipped()
    {
        await ResetAsync();
        var build = NewBuild(BuildStatus.Running, T0);
        await SeedAsync(build);
        var valid = Guid.NewGuid();
        await SeedAsync(
            TestRunRow(build.Id, "Started", Snapshot(Guid.NewGuid()), T0),
            TestRunRow(build.Id, "Completed", Snapshot(Guid.NewGuid()), T0.AddSeconds(1)),
            TestRunRow(build.Id, "Started", null, T0),
            TestRunRow(build.Id, "Started", "not json", T0),
            TestRunRow(build.Id, "Started", "[]", T0),
            TestRunRow(build.Id, "Started", "{}", T0),
            TestRunRow(build.Id, "Started", "{\"testRunId\":5}", T0),
            TestRunRow(build.Id, "Started", "{\"testRunId\":\"not-a-guid\"}", T0),
            TestRunRow(build.Id, "Completed", null, T0.AddSeconds(1)),
            TestRunRow(build.Id, "Started", Snapshot(valid), T0.AddSeconds(2)),
            TestRunRow(build.Id, "Completed", Snapshot(valid), T0.AddSeconds(3)));

        var sample = Assert.Single(OfPhase(await ReadSamplesAsync(), AnalyticsPhase.TestRun));
        Assert.Equal(T0.AddSeconds(2), sample.Start);
        Assert.Equal(1000L, sample.DurationMs);
    }

    [Fact]
    public async Task Sample_cap_keeps_the_newest()
    {
        await ResetAsync();
        var build = NewBuild(BuildStatus.Complete, T0);
        await SeedAsync(build);
        var olderRun = Guid.NewGuid();
        var newerRun = Guid.NewGuid();
        await SeedAsync(
            HistoryRow(build.Id, "Build", "Completed", "Running", "Complete", T0.AddSeconds(10), started: T0, elapsedMs: 1000),
            HistoryRow(build.Id, "Build", "Completed", "Running", "Complete", T0.AddSeconds(20), started: T0.AddSeconds(10), elapsedMs: 2000),
            TestRunRow(build.Id, "Started", Snapshot(olderRun), T0),
            TestRunRow(build.Id, "Completed", Snapshot(olderRun), T0.AddSeconds(1)),
            TestRunRow(build.Id, "Started", Snapshot(newerRun), T0.AddSeconds(2)),
            TestRunRow(build.Id, "Completed", Snapshot(newerRun), T0.AddSeconds(3)));
        var samples = await ReadSamplesAsync(maxPerPhase: 1);

        var running = Assert.Single(OfPhase(samples, AnalyticsPhase.Running));
        Assert.Equal(2000L, running.DurationMs);
        var run = Assert.Single(OfPhase(samples, AnalyticsPhase.TestRun));
        Assert.Equal(T0.AddSeconds(2), run.Start);
    }

    [Fact]
    public async Task Stats_match_hand_checked_fixture()
    {
        await ResetAsync();
        var pendingOld = NewBuild(BuildStatus.Pending, T0);
        var pendingNew = NewBuild(BuildStatus.Pending, T0.AddMinutes(45));
        var running = NewBuild(BuildStatus.Running, T0.AddMinutes(30));
        var c1 = NewBuild(BuildStatus.Complete, T0);
        var c2 = NewBuild(BuildStatus.Complete, T0);
        var c3 = NewBuild(BuildStatus.Complete, T0);
        var c4 = NewBuild(BuildStatus.Complete, T0);
        await SeedAsync(pendingOld, pendingNew, running, c1, c2, c3, c4);

        await SeedAsync(
            TestRunEntity(c1.Id, TestStatus.Passed, T0.AddMinutes(1)),
            TestRunEntity(c1.Id, TestStatus.Failed, T0.AddMinutes(2)),
            TestRunEntity(c2.Id, TestStatus.Failed, T0.AddMinutes(1)),
            TestRunEntity(c2.Id, TestStatus.Passed, T0.AddMinutes(2)),
            TestRunEntity(c3.Id, TestStatus.Passed, T0.AddMinutes(1)),
            TestRunEntity(c4.Id, TestStatus.Running, T0.AddMinutes(1)));

        await SeedAsync(
            HistoryRow(c1.Id, "Build", "Completed", "Running", "Complete", T0.AddMinutes(10), started: T0, elapsedMs: 1000),
            HistoryRow(c1.Id, "Build", "Completed", "Running", "Complete", T0.AddMinutes(11), started: T0, elapsedMs: 2000),
            HistoryRow(c1.Id, "Build", "Completed", "Running", "Complete", T0.AddMinutes(12), started: T0, elapsedMs: 3000),
            HistoryRow(c1.Id, "Build", "Completed", "Running", "Complete", T0.AddMinutes(13), started: T0, elapsedMs: 4000));

        var (p100, p300, p0) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(
            TestRunRow(c2.Id, "Started", Snapshot(p100), T0.AddMinutes(20)),
            TestRunRow(c2.Id, "Completed", Snapshot(p100), T0.AddMinutes(20).AddMilliseconds(100)),
            TestRunRow(c2.Id, "Started", Snapshot(p300), T0.AddMinutes(21)),
            TestRunRow(c2.Id, "Completed", Snapshot(p300), T0.AddMinutes(21).AddMilliseconds(300)),
            TestRunRow(c2.Id, "Started", Snapshot(p0), T0.AddMinutes(22)),
            TestRunRow(c2.Id, "Completed", Snapshot(p0), T0.AddMinutes(22)));

        var stats = await ReadStatsAsync(T0.AddHours(1));

        Assert.Equal(4, stats.RunningDurations.TimedCount);
        Assert.Equal(0, stats.RunningDurations.UntimedCount);
        Assert.Equal(2500.0, stats.RunningDurations.MedianMs);
        Assert.Equal(3700.0, stats.RunningDurations.P90Ms);
        Assert.Equal(2, stats.TestRunDurations.TimedCount);
        Assert.Equal(1, stats.TestRunDurations.UntimedCount);
        Assert.Equal(200.0, stats.TestRunDurations.MedianMs);
        Assert.Equal(280.0, stats.TestRunDurations.P90Ms);
        Assert.Equal(3, stats.TestedBuilds);
        Assert.Equal(2, stats.FirstPassBuilds);
        Assert.Equal(2.0 / 3, stats.FirstPassYield!.Value, 6);
        Assert.Equal(new WipStats(2, TimeSpan.FromHours(1)), stats.PendingWip);
        Assert.Equal(new WipStats(1, TimeSpan.FromMinutes(30)), stats.RunningWip);
    }

    [Fact]
    public async Task Empty_database_gives_zero_counts_and_null_values()
    {
        await ResetAsync();

        var stats = await ReadStatsAsync(T0);

        Assert.Equal(new DurationStats(0, 0, null, null), stats.RunningDurations);
        Assert.Equal(new DurationStats(0, 0, null, null), stats.TestRunDurations);
        Assert.Equal(0, stats.TestedBuilds);
        Assert.Equal(0, stats.FirstPassBuilds);
        Assert.Null(stats.FirstPassYield);
        Assert.Equal(new WipStats(0, null), stats.PendingWip);
        Assert.Equal(new WipStats(0, null), stats.RunningWip);
    }

    private FactoryDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FactoryDbContext>().UseSqlServer(sql.ConnectionString).Options);

    private async Task ResetAsync()
    {
        await using var ctx = CreateContext();
        await ctx.WorkflowHistory.ExecuteDeleteAsync();
        await ctx.TestRuns.ExecuteDeleteAsync();
        await ctx.Parts.ExecuteDeleteAsync();
        await ctx.Builds.ExecuteDeleteAsync();
    }

    private async Task SeedAsync(params object[] entities)
    {
        await using var ctx = CreateContext();
        ctx.AddRange(entities);
        await ctx.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<PhaseSample>> ReadSamplesAsync(int maxPerPhase = AnalyticsService.MaxSamples)
    {
        await using var ctx = CreateContext();
        return await new AnalyticsService(ctx).GetSamplesAsync(maxPerPhase);
    }

    private async Task<PhaseStats> ReadStatsAsync(DateTime now)
    {
        await using var ctx = CreateContext();
        return await new AnalyticsService(ctx, new FakeTime(now)).GetPhaseStatsAsync();
    }

    private static List<PhaseSample> OfPhase(IEnumerable<PhaseSample> samples, AnalyticsPhase phase) =>
        samples.Where(s => s.Phase == phase).ToList();

    private static Build NewBuild(BuildStatus status, DateTime updatedAt) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test build",
        Status = status,
        CreatedAt = updatedAt,
        UpdatedAt = updatedAt,
        WorkflowInstanceId = Guid.NewGuid(),
    };

    private static TestRun TestRunEntity(Guid buildId, TestStatus status, DateTime createdAt) => new()
    {
        Id = Guid.NewGuid(),
        BuildId = buildId,
        Status = status,
        CreatedAt = createdAt,
        UpdatedAt = createdAt,
    };

    private static WorkflowHistoryRecord HistoryRow(
        Guid? buildId, string activity, string eventType, string oldStatus, string newStatus, DateTime recordedAt,
        DateTime? started = null, long? elapsedMs = null, string? snapshot = null) => new()
    {
        Id = Guid.NewGuid(),
        WorkflowInstanceId = Guid.NewGuid(),
        BuildId = buildId,
        EventType = eventType,
        ActivityName = activity,
        OldStatus = oldStatus,
        NewStatus = newStatus,
        StateSnapshot = snapshot,
        RecordedAt = recordedAt,
        ExecutionStarted = started,
        ElapsedMilliseconds = elapsedMs,
    };

    private static WorkflowHistoryRecord TestRunRow(Guid buildId, string eventType, string? snapshot, DateTime recordedAt) =>
        HistoryRow(buildId, "TestRun", eventType, "Pending", "Running", recordedAt, snapshot: snapshot);

    private static string Snapshot(Guid testRunId) => JsonSerializer.Serialize(new { testRunId });

    private sealed class FakeTime(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(now, DateTimeKind.Utc));
    }
}
