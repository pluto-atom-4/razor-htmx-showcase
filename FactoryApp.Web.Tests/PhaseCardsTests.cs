using System.Net;
using System.Text.Json;
using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Pages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryApp.Web.Tests;

[Trait("Category", "Integration")]
public class PhaseCardsTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private static readonly string Station = BoardModel.Stations[0];

    [Fact]
    public async Task Empty_database_renders_zero_and_na()
    {
        await ClearAsync();
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync("/Board?handler=PhaseCards");

        AssertValues(body,
            ("pending-count", "0"), ("pending-age", "n/a"),
            ("running-count", "0"), ("running-age", "n/a"), ("running-median", "n/a"),
            ("running-p90", "n/a"), ("running-n", "0"), ("running-untimed", "0"),
            ("testrun-yield", "n/a"), ("testrun-tested", "0"), ("testrun-median", "n/a"),
            ("testrun-p90", "n/a"), ("testrun-n", "0"), ("testrun-untimed", "0"));
    }

    [Fact]
    public async Task Cards_show_fixture_values()
    {
        await ClearAsync();
        var now = DateTime.UtcNow;
        await AddBuildAsync(BuildStatus.Pending, now.AddHours(-3));
        await AddBuildAsync(BuildStatus.Running, now.AddHours(-2));
        var passedBuild = await AddBuildAsync(BuildStatus.Complete, now);
        var failedBuild = await AddBuildAsync(BuildStatus.Complete, now);
        await AddTestRunAsync(passedBuild, TestStatus.Passed);
        await AddTestRunAsync(failedBuild, TestStatus.Failed);
        foreach (var elapsed in new long[] { 1000, 2000, 3000, 4000 })
        {
            await AddRunningSampleAsync(passedBuild, elapsed);
        }
        await AddTestRunPairAsync(passedBuild, 100);
        await AddTestRunPairAsync(failedBuild, 300);
        await AddTestRunPairAsync(passedBuild, 0);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync("/Board?handler=PhaseCards");

        AssertValues(body,
            ("pending-count", "1"), ("pending-age", "3.0 h"),
            ("running-count", "1"), ("running-age", "2.0 h"), ("running-median", "2.5 s"),
            ("running-p90", "3.7 s"), ("running-n", "4"), ("running-untimed", "0"),
            ("testrun-yield", "50%"), ("testrun-tested", "2"), ("testrun-median", "200 ms"),
            ("testrun-p90", "280 ms"), ("testrun-n", "2"), ("testrun-untimed", "1"));
    }

    [Fact]
    public async Task Board_renders_cards_inside_the_event_source()
    {
        await ClearAsync();
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync("/Board");

        var live = body.IndexOf("<div id=\"board-live\" hx-ext=\"sse\" sse-connect=\"/events\">", StringComparison.Ordinal);
        var cards = body.IndexOf(
            "<div id=\"phase-cards\" class=\"phase-cards\" hx-get=\"/Board?handler=PhaseCards\" "
            + "hx-trigger=\"sse:analytics-changed, sse:resync, board:resync from:body\" "
            + "hx-swap=\"outerHTML\" hx-sync=\"this:replace\">",
            StringComparison.Ordinal);
        var pending = body.IndexOf("id=\"column-Pending\"", StringComparison.Ordinal);
        Assert.True(live >= 0, "Board does not connect to /events.");
        Assert.True(cards > live, "Phase cards are not inside the event source.");
        Assert.True(pending > cards, "Phase cards are not before the columns.");
    }

    [Fact]
    public async Task Cards_reflect_a_new_test_run()
    {
        await ClearAsync();
        var now = DateTime.UtcNow;
        var passedBuild = await AddBuildAsync(BuildStatus.Complete, now);
        var failedBuild = await AddBuildAsync(BuildStatus.Complete, now);
        await AddTestRunAsync(passedBuild, TestStatus.Passed);
        await AddTestRunAsync(failedBuild, TestStatus.Failed);
        await AddTestRunPairAsync(passedBuild, 0);
        var running = await AddBuildAsync(BuildStatus.Running, now);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);
        var token = await AuthTestClient.FetchAntiforgeryTokenAsync(client, "/Board");

        using var response = await client.PostAsync(
            AuthTestClient.SubmitTestRunPath, BoardDb.SubmitTestRunForm(token, running, "Passed", Station, null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await client.GetStringAsync("/Board?handler=PhaseCards");
        AssertValues(body,
            ("testrun-yield", "67%"), ("testrun-tested", "3"), ("testrun-untimed", "2"));
    }

    [Fact]
    public async Task Board_still_renders_columns_when_statistics_fail()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);
        await RenameHistoryAsync("WorkflowHistory", "WorkflowHistory_off");
        try
        {
            using var response = await client.GetAsync("/Board");
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("id=\"column-Pending\"", body);
            Assert.Contains("Statistics unavailable.", body);
            Assert.Contains("hx-get=\"/Board?handler=PhaseCards\"", body);
            Assert.DoesNotContain("id=\"pending-count\"", body);
        }
        finally
        {
            await RenameHistoryAsync("WorkflowHistory_off", "WorkflowHistory");
        }
    }

    private async Task RenameHistoryAsync(string from, string to)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        await db.Database.ExecuteSqlAsync($"EXEC sp_rename {from}, {to}");
    }

    [Fact]
    public async Task Anonymous_htmx_cards_get_gets_401_with_hx_redirect()
    {
        using var client = AuthTestClient.CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/Board?handler=PhaseCards");
        request.Headers.Add("HX-Request", "true");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("HX-Redirect", out var values), "HX-Redirect header missing.");
        Assert.StartsWith($"{AuthTestClient.LoginPath}?ReturnUrl=", Assert.Single(values));
    }

    private static void AssertValues(string body, params (string Id, string Value)[] values)
    {
        foreach (var (id, value) in values)
        {
            Assert.Contains($"<dd id=\"{id}\">{value}</dd>", body);
        }
    }

    private async Task ClearAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        await db.WorkflowHistory.ExecuteDeleteAsync();
        await db.TestRuns.ExecuteDeleteAsync();
        await db.Parts.ExecuteDeleteAsync();
        await db.Builds.ExecuteDeleteAsync();
    }

    private async Task<Guid> AddBuildAsync(BuildStatus status, DateTime updatedAt)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        var build = new Build
        {
            Id = Guid.NewGuid(),
            Name = $"Phase build {Guid.NewGuid():N}",
            Status = status,
            CreatedAt = updatedAt,
            UpdatedAt = updatedAt,
        };
        db.Builds.Add(build);
        await db.SaveChangesAsync();
        return build.Id;
    }

    private async Task AddTestRunAsync(Guid buildId, TestStatus status)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        db.TestRuns.Add(new TestRun
        {
            Id = Guid.NewGuid(),
            BuildId = buildId,
            Status = status,
        });
        await db.SaveChangesAsync();
    }

    private async Task AddRunningSampleAsync(Guid buildId, long elapsedMs)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        var now = DateTime.UtcNow;
        db.WorkflowHistory.Add(new WorkflowHistoryRecord
        {
            Id = Guid.NewGuid(),
            WorkflowInstanceId = Guid.NewGuid(),
            BuildId = buildId,
            EventType = "Completed",
            ActivityName = "Build",
            OldStatus = BuildStatus.Running.ToString(),
            NewStatus = BuildStatus.Complete.ToString(),
            RecordedAt = now,
            ExecutionStarted = now.AddMilliseconds(-elapsedMs),
            ExecutionCompleted = now,
            ElapsedMilliseconds = elapsedMs,
        });
        await db.SaveChangesAsync();
    }

    private async Task AddTestRunPairAsync(Guid buildId, long durationMs)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        var testRunId = Guid.NewGuid();
        var snapshot = JsonSerializer.Serialize(new { testRunId });
        var started = DateTime.UtcNow.AddMinutes(-5);
        db.WorkflowHistory.Add(new WorkflowHistoryRecord
        {
            Id = Guid.NewGuid(),
            WorkflowInstanceId = Guid.NewGuid(),
            BuildId = buildId,
            EventType = "Started",
            ActivityName = "TestRun",
            OldStatus = TestStatus.Pending.ToString(),
            NewStatus = TestStatus.Running.ToString(),
            StateSnapshot = snapshot,
            RecordedAt = started,
            ExecutionStarted = started,
            ExecutionCompleted = started,
        });
        db.WorkflowHistory.Add(new WorkflowHistoryRecord
        {
            Id = Guid.NewGuid(),
            WorkflowInstanceId = Guid.NewGuid(),
            BuildId = buildId,
            EventType = "Completed",
            ActivityName = "TestRun",
            OldStatus = TestStatus.Running.ToString(),
            NewStatus = TestStatus.Passed.ToString(),
            StateSnapshot = snapshot,
            RecordedAt = started.AddMilliseconds(durationMs),
            ExecutionStarted = started,
            ExecutionCompleted = started.AddMilliseconds(durationMs),
        });
        await db.SaveChangesAsync();
    }
}

public class PhaseCardFormatTests
{
    [Theory]
    [InlineData(null, "n/a")]
    [InlineData(0d, "0 ms")]
    [InlineData(999.4, "999 ms")]
    [InlineData(999.5, "1.0 s")]
    [InlineData(59_940d, "59.9 s")]
    [InlineData(59_960d, "1.0 min")]
    [InlineData(3_594_000d, "59.9 min")]
    [InlineData(3_599_999d, "1.0 h")]
    public void Durations_pick_the_unit_after_rounding(double? ms, string expected) =>
        Assert.Equal(expected, BoardModel.FormatDuration(ms));

    [Theory]
    [InlineData(null, "n/a")]
    [InlineData(0d, "0%")]
    [InlineData(1d, "100%")]
    public void Percentages_are_whole_numbers(double? ratio, string expected) =>
        Assert.Equal(expected, BoardModel.FormatPercent(ratio));
}
