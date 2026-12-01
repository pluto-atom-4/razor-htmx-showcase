using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace FactoryApp.Web.Pages;

public class DetailModel(FactoryDbContext db, TimelineService timelines) : PageModel
{
    public const int MaxRows = 200;

    public BuildSnapshot Snapshot { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var snapshot = await LoadAsync(id, ct);
        if (snapshot is null)
        {
            return NotFound();
        }

        Snapshot = snapshot;
        return Page();
    }

    public async Task<IActionResult> OnGetLiveAsync(Guid id, CancellationToken ct)
    {
        var snapshot = await LoadAsync(id, ct);
        if (snapshot is null)
        {
            return NotFound();
        }

        return Partial("_BuildLive", snapshot);
    }

    private async Task<BuildSnapshot?> LoadAsync(Guid id, CancellationToken ct)
    {
        var header = await db.Builds
            .AsNoTracking()
            .Where(b => b.Id == id)
            .Select(b => new BuildHeader(b.Id, b.Name, b.Description, b.Status, b.CreatedAt, b.UpdatedAt))
            .SingleOrDefaultAsync(ct);
        if (header is null)
        {
            return null;
        }

        var timeline = await timelines.GetAsync(id, ct);

        var parts = await db.Parts
            .AsNoTracking()
            .Where(p => p.BuildId == id)
            .OrderBy(p => p.Name)
            .ThenBy(p => p.SKU)
            .ThenBy(p => p.Id)
            .Take(MaxRows)
            .Select(p => new DetailPart(p.Id, p.Name, p.SKU, p.Quantity))
            .ToListAsync(ct);

        var testRuns = await db.TestRuns
            .AsNoTracking()
            .Where(t => t.BuildId == id)
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Take(MaxRows)
            .Select(t => new DetailTestRun(t.Id, t.Status, t.FailureCode, t.Result, t.CreatedAt, t.CompletedAt))
            .ToListAsync(ct);

        return new BuildSnapshot(header, new PartsAndRuns(parts, testRuns), timeline);
    }

    public record BuildSnapshot(BuildHeader Header, PartsAndRuns Related, BuildTimeline Timeline);

    public record BuildHeader(
        Guid Id,
        string Name,
        string? Description,
        BuildStatus Status,
        DateTime CreatedAt,
        DateTime UpdatedAt);

    public record DetailPart(Guid Id, string Name, string Sku, decimal Quantity);

    public record DetailTestRun(
        Guid Id,
        TestStatus Status,
        string? FailureCode,
        string? Result,
        DateTime CreatedAt,
        DateTime? CompletedAt);

    public record PartsAndRuns(IReadOnlyList<DetailPart> Parts, IReadOnlyList<DetailTestRun> TestRuns);
}
