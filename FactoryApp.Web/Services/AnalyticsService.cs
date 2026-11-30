using System.Text.Json;
using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FactoryApp.Web.Services;

public enum AnalyticsPhase
{
    Running,
    TestRun,
}

public sealed record PhaseSample(AnalyticsPhase Phase, Guid BuildId, DateTime Start, long DurationMs, bool Timed);

public sealed class AnalyticsService(FactoryDbContext db, TimeProvider? time = null)
{
    public const int MaxSamples = 5000;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<IReadOnlyList<PhaseSample>> GetSamplesAsync(int maxPerPhase = MaxSamples, CancellationToken ct = default)
    {
        maxPerPhase = Math.Clamp(maxPerPhase, 0, MaxSamples);
        var runningRows = await db.WorkflowHistory.AsNoTracking()
            .Where(h => h.ActivityName == "Build" && h.OldStatus == "Running"
                && h.ElapsedMilliseconds != null && h.BuildId != null)
            .OrderByDescending(h => h.RecordedAt).ThenByDescending(h => h.Id)
            .Take(maxPerPhase)
            .Select(h => new { h.BuildId, h.ExecutionStarted, h.RecordedAt, h.ElapsedMilliseconds })
            .ToListAsync(ct);

        var samples = new List<PhaseSample>();
        foreach (var row in runningRows)
        {
            var durationMs = row.ElapsedMilliseconds!.Value;
            samples.Add(new PhaseSample(AnalyticsPhase.Running, row.BuildId!.Value,
                row.ExecutionStarted ?? row.RecordedAt, durationMs, durationMs > 0));
        }

        var testRunRows = await db.WorkflowHistory.AsNoTracking()
            .Where(h => h.ActivityName == "TestRun" && h.BuildId != null)
            .OrderByDescending(h => h.RecordedAt).ThenByDescending(h => h.Id)
            .Take(2 * maxPerPhase)
            .Select(h => new { h.BuildId, h.EventType, h.StateSnapshot, h.RecordedAt })
            .ToListAsync(ct);

        var starts = new Dictionary<Guid, DateTime>();
        foreach (var row in testRunRows.Where(r => r.EventType == "Started"))
        {
            if (TestRunId(row.StateSnapshot) is { } startedId)
            {
                starts.TryAdd(startedId, row.RecordedAt);
            }
        }

        var testRunSamples = new List<PhaseSample>();
        foreach (var row in testRunRows.Where(r => r.EventType is "Completed" or "Failed"))
        {
            if (TestRunId(row.StateSnapshot) is not { } id || !starts.Remove(id, out var start))
            {
                continue;
            }

            var durationMs = Math.Max(0L, (long)(row.RecordedAt - start).TotalMilliseconds);
            testRunSamples.Add(new PhaseSample(AnalyticsPhase.TestRun, row.BuildId!.Value, start, durationMs, durationMs > 0));
        }

        samples.AddRange(testRunSamples.Take(maxPerPhase));
        return samples;
    }

    public async Task<PhaseStats> GetPhaseStatsAsync(CancellationToken ct = default)
    {
        var samples = await GetSamplesAsync(MaxSamples, ct);
        var now = _time.GetUtcNow().UtcDateTime;

        var firstFinished = db.Builds.AsNoTracking().Select(b => b.TestRuns
            .Where(t => t.Status == TestStatus.Passed || t.Status == TestStatus.Failed)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .Select(t => (TestStatus?)t.Status)
            .FirstOrDefault());
        var testedBuilds = await firstFinished.CountAsync(s => s != null, ct);
        var firstPassBuilds = await firstFinished.CountAsync(s => s == TestStatus.Passed, ct);

        var wipGroups = await db.Builds.AsNoTracking()
            .Where(b => b.Status == BuildStatus.Pending || b.Status == BuildStatus.Running)
            .GroupBy(b => b.Status)
            .Select(g => new { Status = g.Key, Count = g.Count(), Oldest = g.Min(b => b.UpdatedAt) })
            .ToListAsync(ct);

        WipStats Wip(BuildStatus status)
        {
            var group = wipGroups.FirstOrDefault(g => g.Status == status);
            if (group is null)
            {
                return new WipStats(0, null);
            }

            var age = now - group.Oldest;
            return new WipStats(group.Count, age > TimeSpan.Zero ? age : TimeSpan.Zero);
        }

        return new PhaseStats(
            DurationStats.From(samples.Where(s => s.Phase == AnalyticsPhase.Running)),
            DurationStats.From(samples.Where(s => s.Phase == AnalyticsPhase.TestRun)),
            testedBuilds,
            firstPassBuilds,
            Wip(BuildStatus.Pending),
            Wip(BuildStatus.Running));
    }

    private static Guid? TestRunId(string? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(snapshot);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("testRunId", out var value)
                || value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return value.TryGetGuid(out var id) ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
