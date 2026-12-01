using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;

namespace FactoryApp.Web.Pages;

public class BoardModel(FactoryDbContext db, BuildService builds, IEventHub events, AnalyticsService analytics, ParetoService pareto, ILogger<BoardModel> logger) : PageModel
{
    public static readonly string[] Stations = ["ASSEMBLY-1", "TEST-BAY-1", "TEST-BAY-2"];

    public IReadOnlyList<BoardColumn> Columns { get; private set; } = [];

    public PhaseStats? Stats { get; private set; }

    public IReadOnlyList<ParetoItem>? Pareto { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var columns = new List<BoardColumn>();
        foreach (var status in Enum.GetValues<BuildStatus>())
        {
            columns.Add(await LoadColumnAsync(status, ct));
        }

        Columns = columns;
        // A statistics failure must not take the columns down with it.
        try
        {
            Stats = await analytics.GetPhaseStatsAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Phase statistics could not be read.");
        }

        try
        {
            Pareto = await pareto.GetAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Failure Pareto could not be read.");
        }
    }

    public async Task<IActionResult> OnPostChangeStatusAsync([FromForm] ChangeStatusInput input, CancellationToken ct)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(input.NewStatus))
        {
            return UnprocessableFragment("Invalid request.");
        }

        if (string.IsNullOrWhiteSpace(input.Station) || Array.IndexOf(Stations, input.Station) < 0)
        {
            return UnprocessableFragment("Unknown station.");
        }

        var operatorEmail = User.FindFirstValue(ClaimTypes.Email);
        var result = await builds.ChangeStatusAsync(
            input.BuildId, input.NewStatus, input.Station, operatorEmail ?? string.Empty, ct);

        if (result.Outcome == TransitionOutcome.NotFound)
        {
            return NotFound();
        }

        if (result.Outcome == TransitionOutcome.Invalid)
        {
            return UnprocessableFragment(result.Error ?? "Invalid request.");
        }

        // Runs only after commit; any new BuildService caller must publish too.
        events.Publish(EventNames.Column(result.Event!.OldStatus), input.BuildId);
        events.Publish(EventNames.Column(input.NewStatus), input.BuildId);
        events.Publish(EventNames.AnalyticsChanged, input.BuildId);

        var oldColumn = await LoadColumnAsync(result.Event!.OldStatus, ct);
        var newColumn = await LoadColumnAsync(input.NewStatus, ct);
        return Partial("_MoveResult", new MoveResult(oldColumn, newColumn));
    }

    public async Task<IActionResult> OnPostSubmitTestRunAsync([FromForm] SubmitTestRunInput input, CancellationToken ct)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(input.Result))
        {
            return UnprocessableFragment("Invalid request.");
        }

        if (string.IsNullOrWhiteSpace(input.Station) || Array.IndexOf(Stations, input.Station) < 0)
        {
            return UnprocessableFragment("Unknown station.");
        }

        var operatorEmail = User.FindFirstValue(ClaimTypes.Email);
        var result = await builds.SubmitTestRunAsync(
            input.BuildId, input.Result, input.Station, operatorEmail ?? string.Empty, input.FailureCode, ct);

        if (result.Outcome == TransitionOutcome.NotFound)
        {
            return NotFound();
        }

        if (result.Outcome == TransitionOutcome.Invalid)
        {
            return UnprocessableFragment(result.Error ?? "Invalid request.");
        }

        events.Publish(EventNames.Column(BuildStatus.Running), input.BuildId);
        events.Publish(EventNames.AnalyticsChanged, input.BuildId);

        var runningColumn = await LoadColumnAsync(BuildStatus.Running, ct);
        return new PartialViewResult
        {
            ViewName = "_Column",
            ViewData = new ViewDataDictionary<BoardColumn>(ViewData, runningColumn) { ["Oob"] = true },
        };
    }

    public async Task<IActionResult> OnGetColumnAsync([FromQuery] string? status, CancellationToken ct)
    {
        if (Array.IndexOf(Enum.GetNames<BuildStatus>(), status) < 0)
        {
            return UnprocessableFragment("Invalid request.");
        }

        return Partial("_Column", await LoadColumnAsync(Enum.Parse<BuildStatus>(status!), ct));
    }

    public async Task<IActionResult> OnGetPhaseCardsAsync(CancellationToken ct) =>
        Partial("_PhaseCards", await analytics.GetPhaseStatsAsync(ct));

    public async Task<IActionResult> OnGetParetoAsync(CancellationToken ct) => Partial("_Pareto", await pareto.GetAsync(ct));

    // Each column is capped at 200 cards on its own, so the page and a move response agree.
    // Flat subquery values: a nullable record from FirstOrDefault is not reliably null in EF.
    private async Task<BoardColumn> LoadColumnAsync(BuildStatus status, CancellationToken ct)
    {
        var rows = await db.Builds
            .AsNoTracking()
            .Where(b => b.Status == status)
            .OrderByDescending(b => b.UpdatedAt)
            .ThenBy(b => b.Name)
            .ThenBy(b => b.Id)
            .Take(200)
            .Select(b => new
            {
                b.Id,
                b.Name,
                b.Status,
                b.UpdatedAt,
                LatestStatus = b.TestRuns
                    .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
                    .Select(t => (TestStatus?)t.Status)
                    .FirstOrDefault(),
                LatestFailureCode = b.TestRuns
                    .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
                    .Select(t => t.FailureCode)
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        var cards = rows
            .Select(r => new BoardCard(r.Id, r.Name, r.Status, r.UpdatedAt,
                r.LatestStatus is { } latest ? new TestSummary(latest, r.LatestFailureCode) : null))
            .ToList();

        return new BoardColumn(status, cards);
    }

    public static string FormatDuration(double? ms)
    {
        if (ms is not { } value)
        {
            return "n/a";
        }

        // The unit is chosen after rounding, so a value never prints as "1000 ms" or "60.0 s".
        var millis = Math.Round(value, MidpointRounding.AwayFromZero);
        if (millis < 1000)
        {
            return millis.ToString("0", CultureInfo.InvariantCulture) + " ms";
        }

        var seconds = Math.Round(value / 1000, 1, MidpointRounding.AwayFromZero);
        if (seconds < 60)
        {
            return seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        }

        var minutes = Math.Round(value / 60_000, 1, MidpointRounding.AwayFromZero);
        if (minutes < 60)
        {
            return minutes.ToString("0.0", CultureInfo.InvariantCulture) + " min";
        }

        return (value / 3_600_000).ToString("0.0", CultureInfo.InvariantCulture) + " h";
    }

    public static string FormatPercent(double? ratio) =>
        ratio is not { } value ? "n/a" : (value * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static ContentResult UnprocessableFragment(string message) => new()
    {
        StatusCode = StatusCodes.Status422UnprocessableEntity,
        ContentType = "text/html",
        Content = $"<p class=\"error\" role=\"alert\">{HtmlEncoder.Default.Encode(message)}</p>",
    };

    public record BoardCard(Guid Id, string Name, BuildStatus Status, DateTime UpdatedAt, TestSummary? LatestTest = null);

    public record TestSummary(TestStatus Status, string? FailureCode);

    public record BoardColumn(BuildStatus Status, IReadOnlyList<BoardCard> Cards);

    public record MoveResult(BoardColumn Old, BoardColumn New);

    public class ChangeStatusInput
    {
        public Guid BuildId { get; set; }
        public BuildStatus NewStatus { get; set; }
        public string? Station { get; set; }
    }

    public class SubmitTestRunInput
    {
        public Guid BuildId { get; set; }
        public TestStatus Result { get; set; }
        public string? Station { get; set; }
        public string? FailureCode { get; set; }
    }
}
