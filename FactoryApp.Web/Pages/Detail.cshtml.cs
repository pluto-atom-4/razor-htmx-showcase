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

    public BuildHeader Header { get; private set; } = null!;

    public PartsAndRuns Related { get; private set; } = null!;

    public BuildTimeline Timeline { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var header = await db.Builds
            .AsNoTracking()
            .Where(b => b.Id == id)
            .Select(b => new BuildHeader(b.Id, b.Name, b.Description, b.Status, b.CreatedAt, b.UpdatedAt))
            .SingleOrDefaultAsync(ct);
        if (header is null)
        {
            return NotFound();
        }

        Timeline = await timelines.GetAsync(id, ct);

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

        Header = header;
        Related = new PartsAndRuns(parts, testRuns);
        return Page();
    }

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
