using System.Text.Json;
using FactoryApp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FactoryApp.Web.Services;

public sealed record TimelineEntry(Guid Id, DateTime RecordedAt, string Activity, string EventType, string OldStatus, string NewStatus, string? Station, string? Operator, long? ElapsedMilliseconds, string? FailureCode, string? ErrorMessage);

public sealed record BuildTimeline(Guid BuildId, IReadOnlyList<TimelineEntry> Entries, bool Truncated);

public sealed class TimelineService(FactoryDbContext db)
{
    public const int MaxEntries = 200;

    public async Task<BuildTimeline> GetAsync(Guid buildId, CancellationToken ct = default)
    {
        var rows = await db.WorkflowHistory.AsNoTracking()
            .Where(h => h.BuildId == buildId)
            .OrderByDescending(h => h.RecordedAt)
            .ThenByDescending(h => h.EventType == "Started" ? 0 : 1)
            .ThenByDescending(h => h.Id)
            .Take(MaxEntries + 1)
            .ToListAsync(ct);

        var failed = await db.TestRuns.AsNoTracking()
            .Where(t => t.BuildId == buildId && t.FailureCode != null)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Take(MaxEntries)
            .Select(t => new { t.Id, t.FailureCode })
            .ToListAsync(ct);
        // Must match the StateSnapshot text written by BuildService and FixtureSeeder.
        var codes = failed.ToDictionary(t => JsonSerializer.Serialize(new { testRunId = t.Id }), t => t.FailureCode);

        var entries = rows.Take(MaxEntries).Reverse()
            .Select(row => new TimelineEntry(
                row.Id,
                row.RecordedAt,
                row.ActivityName,
                row.EventType,
                row.OldStatus,
                row.NewStatus,
                row.Station,
                row.Operator,
                row.ElapsedMilliseconds,
                row.ActivityName == "TestRun" && row.EventType == "Failed" && row.StateSnapshot is { } snapshot
                    ? codes.GetValueOrDefault(snapshot)
                    : null,
                row.ErrorMessage))
            .ToList();

        return new BuildTimeline(buildId, entries, rows.Count > MaxEntries);
    }
}
