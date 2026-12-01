using System.Text.Json;
using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace FactoryApp.Web.Tests;

[Trait("Category", "Integration")]
public class TimelineServiceTests(SqlFixture sql) : IClassFixture<SqlFixture>
{
    private static readonly DateTime T0 = new(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);
    private const string Station = "ASSEMBLY-1";
    private const string TestStation = "TEST-BAY-1";
    private const string Operator = "op@example.com";
    private const string Technician = "tech@example.com";

    [Fact]
    public async Task Entries_are_oldest_first_with_station_operator_elapsed_and_error()
    {
        var buildId = await SeedBuildAsync();
        var runId = Guid.NewGuid();
        await SeedAsync([
            Row(buildId, T0, "Build", "Started", station: Station, op: Operator),
            Row(buildId, T0.AddSeconds(1), "TestRun", "Started", station: TestStation, op: Technician, snapshot: Snapshot(runId)),
            Row(buildId, T0.AddSeconds(2), "TestRun", "Failed", station: TestStation, op: Technician, elapsedMs: 0,
                snapshot: Snapshot(runId), error: "Voltage out of tolerance: 11.8V"),
            Row(buildId, T0.AddSeconds(3), "Build", "Failed", station: TestStation, op: Operator, elapsedMs: 3000),
            Run(runId, buildId, TestStatus.Failed, FailureCodes.SensorFault, T0.AddSeconds(2)),
        ]);

        var timeline = await ReadAsync(buildId);

        Assert.Equal(buildId, timeline.BuildId);
        Assert.False(timeline.Truncated);
        Assert.Collection(timeline.Entries,
            e =>
            {
                Assert.Equal("Build", e.Activity);
                Assert.Equal("Started", e.EventType);
                Assert.Equal(T0, e.RecordedAt);
                Assert.Equal(Station, e.Station);
                Assert.Equal(Operator, e.Operator);
                Assert.Null(e.ElapsedMilliseconds);
                Assert.Null(e.FailureCode);
                Assert.Null(e.ErrorMessage);
            },
            e =>
            {
                Assert.Equal("TestRun", e.Activity);
                Assert.Equal("Started", e.EventType);
                Assert.Equal(TestStation, e.Station);
                Assert.Equal(Technician, e.Operator);
                Assert.Null(e.ElapsedMilliseconds);
                Assert.Null(e.FailureCode);
            },
            e =>
            {
                Assert.Equal("TestRun", e.Activity);
                Assert.Equal("Failed", e.EventType);
                Assert.Equal(0L, e.ElapsedMilliseconds);
                Assert.Equal(FailureCodes.SensorFault, e.FailureCode);
                Assert.Equal("Voltage out of tolerance: 11.8V", e.ErrorMessage);
            },
            e =>
            {
                Assert.Equal("Build", e.Activity);
                Assert.Equal("Failed", e.EventType);
                Assert.Equal(3000L, e.ElapsedMilliseconds);
                Assert.Equal(TestStation, e.Station);
                Assert.Equal(Operator, e.Operator);
                Assert.Null(e.ErrorMessage);
            });
    }

    [Fact]
    public async Task Started_sorts_before_the_end_row_at_the_same_time()
    {
        var buildId = await SeedBuildAsync();
        var runId = Guid.NewGuid();
        await SeedAsync([
            Row(buildId, T0, "TestRun", "Completed", station: TestStation, op: Technician, elapsedMs: 0, snapshot: Snapshot(runId)),
            Row(buildId, T0, "TestRun", "Started", station: TestStation, op: Technician, snapshot: Snapshot(runId)),
        ]);

        var timeline = await ReadAsync(buildId);

        Assert.Equal(new[] { "Started", "Completed" }, timeline.Entries.Select(e => e.EventType));
    }

    [Fact]
    public async Task Failure_code_is_set_only_on_the_matching_failed_test_run_row()
    {
        var buildId = await SeedBuildAsync();
        var failedRun = Guid.NewGuid();
        var passedRun = Guid.NewGuid();
        await SeedAsync([
            Run(failedRun, buildId, TestStatus.Failed, FailureCodes.SensorFault, T0),
            Run(passedRun, buildId, TestStatus.Passed, null, T0.AddSeconds(2)),
            Row(buildId, T0, "TestRun", "Started", snapshot: Snapshot(failedRun)),
            Row(buildId, T0.AddSeconds(1), "TestRun", "Failed", snapshot: Snapshot(failedRun)),
            Row(buildId, T0.AddSeconds(2), "TestRun", "Started", snapshot: Snapshot(passedRun)),
            Row(buildId, T0.AddSeconds(3), "TestRun", "Completed", snapshot: Snapshot(passedRun)),
            Row(buildId, T0.AddSeconds(4), "Build", "Failed"),
        ]);

        var timeline = await ReadAsync(buildId);

        var coded = Assert.Single(timeline.Entries, e => e.FailureCode is not null);
        Assert.Equal("TestRun", coded.Activity);
        Assert.Equal("Failed", coded.EventType);
        Assert.Equal(FailureCodes.SensorFault, coded.FailureCode);
    }

    [Fact]
    public async Task Missing_malformed_or_unmatched_snapshot_gives_no_failure_code()
    {
        var buildId = await SeedBuildAsync();
        await SeedAsync([Run(Guid.NewGuid(), buildId, TestStatus.Failed, FailureCodes.Leak, T0)]);
        await SeedAsync([
            Row(buildId, T0.AddSeconds(1), "TestRun", "Failed", snapshot: null),
            Row(buildId, T0.AddSeconds(2), "TestRun", "Failed", snapshot: "not json"),
            Row(buildId, T0.AddSeconds(3), "TestRun", "Failed", snapshot: Snapshot(Guid.NewGuid())),
        ]);

        var timeline = await ReadAsync(buildId);

        Assert.Equal(3, timeline.Entries.Count);
        Assert.All(timeline.Entries, e => Assert.Null(e.FailureCode));
    }

    [Fact]
    public async Task Other_builds_are_excluded_and_unknown_build_is_empty()
    {
        var buildA = await SeedBuildAsync();
        var buildB = await SeedBuildAsync();
        await SeedAsync([
            Row(buildA, T0, "Build", "Started"),
            Row(buildA, T0.AddSeconds(1), "Build", "Failed"),
            Row(buildB, T0.AddSeconds(2), "Build", "Started"),
        ]);

        var timeline = await ReadAsync(buildA);
        var unknown = await ReadAsync(Guid.NewGuid());

        Assert.Equal(new[] { T0, T0.AddSeconds(1) }, timeline.Entries.Select(e => e.RecordedAt));
        Assert.Empty(unknown.Entries);
        Assert.False(unknown.Truncated);
    }

    [Fact]
    public async Task Exactly_200_rows_are_not_truncated()
    {
        var buildId = await SeedBuildAsync();
        await SeedAsync(Enumerable.Range(0, TimelineService.MaxEntries).Select(i => Row(buildId, T0.AddSeconds(i))));

        var timeline = await ReadAsync(buildId);

        Assert.Equal(TimelineService.MaxEntries, timeline.Entries.Count);
        Assert.False(timeline.Truncated);
        Assert.Equal(T0, timeline.Entries[0].RecordedAt);
        Assert.Equal(T0.AddSeconds(TimelineService.MaxEntries - 1), timeline.Entries[^1].RecordedAt);
    }

    [Fact]
    public async Task More_than_200_rows_keep_the_latest_200()
    {
        var buildId = await SeedBuildAsync();
        await SeedAsync(Enumerable.Range(0, TimelineService.MaxEntries + 1).Select(i => Row(buildId, T0.AddSeconds(i))));

        var timeline = await ReadAsync(buildId);

        Assert.Equal(TimelineService.MaxEntries, timeline.Entries.Count);
        Assert.True(timeline.Truncated);
        Assert.Equal(T0.AddSeconds(1), timeline.Entries[0].RecordedAt);
        Assert.Equal(T0.AddSeconds(TimelineService.MaxEntries), timeline.Entries[^1].RecordedAt);
    }

    private FactoryDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FactoryDbContext>().UseSqlServer(sql.ConnectionString).Options);

    private async Task<Guid> SeedBuildAsync()
    {
        var buildId = Guid.NewGuid();
        await SeedAsync([new Build
        {
            Id = buildId,
            Name = "Timeline build",
            CreatedAt = T0,
            UpdatedAt = T0,
            WorkflowInstanceId = Guid.NewGuid(),
        }]);
        return buildId;
    }

    private async Task SeedAsync(IEnumerable<object> entities)
    {
        await using var ctx = CreateContext();
        ctx.AddRange(entities);
        await ctx.SaveChangesAsync();
    }

    private async Task<BuildTimeline> ReadAsync(Guid buildId)
    {
        await using var ctx = CreateContext();
        return await new TimelineService(ctx).GetAsync(buildId);
    }

    private static WorkflowHistoryRecord Row(
        Guid buildId, DateTime recordedAt, string activity = "Build", string eventType = "Started",
        string? station = null, string? op = null, long? elapsedMs = null, string? snapshot = null, string? error = null) => new()
    {
        Id = Guid.NewGuid(),
        WorkflowInstanceId = Guid.NewGuid(),
        BuildId = buildId,
        EventType = eventType,
        ActivityName = activity,
        OldStatus = "Pending",
        NewStatus = "Running",
        StateSnapshot = snapshot,
        ErrorMessage = error,
        RecordedAt = recordedAt,
        ElapsedMilliseconds = elapsedMs,
        Station = station,
        Operator = op,
    };

    private static TestRun Run(Guid id, Guid buildId, TestStatus status, string? failureCode, DateTime createdAt) => new()
    {
        Id = id,
        BuildId = buildId,
        Status = status,
        FailureCode = failureCode,
        CreatedAt = createdAt,
        UpdatedAt = createdAt,
    };

    private static string Snapshot(Guid testRunId) => JsonSerializer.Serialize(new { testRunId });
}
