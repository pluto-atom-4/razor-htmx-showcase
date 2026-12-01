using System.Net;
using System.Text.RegularExpressions;
using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Pages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryApp.Web.Tests;

[Trait("Category", "Integration")]
public class BuildDetailPageTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private const string FailedBuildId = "10000000-0000-0000-0000-000000000005";
    private const string DecimalBuildId = "10000000-0000-0000-0000-000000000011";
    private const string PendingBuildId = "10000000-0000-0000-0000-000000000001";

    [Fact]
    public async Task Anonymous_detail_redirects_to_login()
    {
        using var anonymous = AuthTestClient.CreateClient(factory);

        var response = await anonymous.GetAsync($"/Builds/{FailedBuildId}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(AuthTestClient.LoginPath, HtmlAssert.PathAndQuery(response));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("3f2b1c4e-8d7a-4b6c-9e10-5a4d3c2b1a00")]
    public async Task Unknown_or_malformed_id_is_404(string id)
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        using var response = await client.GetAsync($"/Builds/{id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Detail_shows_the_header_of_a_seeded_build()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{FailedBuildId}");

        Assert.Contains("<h1 id=\"build-name\">Failed Build B</h1>", body);
        Assert.Contains("<dd id=\"build-status\">Failed</dd>", body);
        Assert.Contains("<p id=\"build-description\">Build failed during testing phase</p>", body);
        var live = body.IndexOf("<div id=\"build-live\" hx-ext=\"sse\" sse-connect=\"/events\">", StringComparison.Ordinal);
        var partsAndRuns = body.IndexOf("<div id=\"parts-and-runs\">", StringComparison.Ordinal);
        Assert.True(live >= 0 && partsAndRuns > live, "Parts and runs are not inside the build live region.");
    }

    [Fact]
    public async Task Detail_connects_to_events_once_and_the_inner_element_carries_triggers()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{FailedBuildId}");

        Assert.Equal(1, Regex.Matches(body, "sse-connect=").Count);
        var live = body.IndexOf("<div id=\"build-live\" hx-ext=\"sse\" sse-connect=\"/events\">", StringComparison.Ordinal);
        var detail = body.IndexOf(DetailOpenTag(FailedBuildId), StringComparison.Ordinal);
        Assert.True(live >= 0 && detail > live, "Build detail element is not inside the event source.");
    }

    [Fact]
    public async Task Live_handler_returns_only_the_detail_element()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        using var response = await client.GetAsync($"/Builds/{FailedBuildId}?handler=Live");
        var body = (await response.Content.ReadAsStringAsync()).Trim();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("<div id=\"build-detail\"", body, StringComparison.Ordinal);
        Assert.Contains(DetailOpenTag(FailedBuildId), body);
        Assert.Contains("<dd id=\"build-status\">Failed</dd>", body);
        Assert.Contains("build-description", body);
        Assert.Contains("parts-and-runs", body);
        Assert.Contains("<section id=\"timeline\">", body);
        Assert.DoesNotContain("<html", body);
        Assert.DoesNotContain("sse-connect", body);
        Assert.DoesNotContain("id=\"build-live\"", body);
        Assert.DoesNotContain("id=\"build-name\"", body);
    }

    [Fact]
    public async Task Live_handler_reflects_a_move_and_a_failed_test_run()
    {
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Pending);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);
        var token = await AuthTestClient.FetchAntiforgeryTokenAsync(client, "/Board");

        using var move = await client.PostAsync(
            AuthTestClient.ChangeStatusPath, BoardDb.MoveForm(token, buildId, "Running", BoardModel.Stations[0]));
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        using var run = await client.PostAsync(
            AuthTestClient.SubmitTestRunPath, BoardDb.SubmitTestRunForm(token, buildId, "Failed", BoardModel.Stations[1], FailureCodes.Leak));
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);

        var body = await client.GetStringAsync($"/Builds/{buildId}?handler=Live");

        Assert.Contains("<dd id=\"build-status\">Running</dd>", body);
        Assert.Equal(1, Regex.Matches(body, "<tr id=\"test-run-").Count);
        Assert.Equal(new[] { "Build", "TestRun", "TestRun" }, Cells(body, "activity"));
        Assert.Contains("<td data-field=\"failure-code\">LEAK</td>", body);
    }

    [Fact]
    public async Task Live_handler_unknown_build_is_404()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        using var response = await client.GetAsync($"/Builds/{Guid.NewGuid()}?handler=Live");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Anonymous_htmx_live_get_gets_401_with_hx_redirect()
    {
        using var client = AuthTestClient.CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/Builds/{FailedBuildId}?handler=Live");
        request.Headers.Add("HX-Request", "true");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("HX-Redirect", out var values), "HX-Redirect header missing.");
        Assert.StartsWith($"{AuthTestClient.LoginPath}?ReturnUrl=", Assert.Single(values));
    }

    [Fact]
    public async Task App_script_wires_resync_and_reload()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var script = await client.GetStringAsync("/app.js");

        Assert.Contains("htmx:sseOpen", script);
        Assert.Contains("htmx:sseError", script);
        Assert.Contains("board:resync", script);
        Assert.Contains("visibilitychange", script);
    }

    [Fact]
    public async Task Parts_are_listed_by_name_with_sku_and_quantity()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{DecimalBuildId}");

        Assert.Equal(new[] { "SKU-HALF-001", "SKU-1.5-002", "SKU-2.75-003" }, Cells(body, "sku"));
        Assert.Equal(new[] { "0.5", "1.5", "2.75" }, Cells(body, "quantity"));
    }

    [Fact]
    public async Task Build_without_parts_runs_or_description_shows_the_empty_texts()
    {
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Pending);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{buildId}");

        Assert.Contains("<p id=\"parts-empty\" class=\"empty\">No parts</p>", body);
        Assert.Contains("<p id=\"test-runs-empty\" class=\"empty\">No test runs</p>", body);
        Assert.DoesNotContain("id=\"build-description\"", body);
    }

    [Fact]
    public async Task Parts_are_capped_at_200()
    {
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Pending);
        await AddPartsAsync(buildId, 201);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{buildId}");

        Assert.Equal(200, Regex.Matches(body, "<tr id=\"part-").Count);
        Assert.Contains("<p id=\"parts-capped\" class=\"empty\">Showing at most 200 parts.</p>", body);
    }

    [Fact]
    public async Task Test_runs_are_capped_at_200()
    {
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Running);
        var baseTime = new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);
        var runs = Enumerable.Range(0, 201)
            .Select(i => new TestRun
            {
                Id = Guid.NewGuid(),
                BuildId = buildId,
                Status = TestStatus.Passed,
                CreatedAt = baseTime.AddSeconds(i),
            })
            .ToArray();
        await AddTestRunsAsync(runs);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{buildId}");

        Assert.Equal(200, Regex.Matches(body, "<tr id=\"test-run-").Count);
        Assert.Contains("<p id=\"test-runs-capped\" class=\"empty\">Showing at most 200 test runs.</p>", body);
        Assert.Contains($"<tr id=\"test-run-{runs[200].Id}\">", body);
        Assert.DoesNotContain($"<tr id=\"test-run-{runs[0].Id}\">", body);
    }

    [Fact]
    public async Task Test_runs_are_newest_first_with_durations()
    {
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Running);
        var baseTime = new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);
        var older = Guid.NewGuid();
        var newer = Guid.NewGuid();
        var newest = Guid.NewGuid();
        await AddTestRunsAsync(
            new TestRun
            {
                Id = older,
                BuildId = buildId,
                Status = TestStatus.Passed,
                CreatedAt = baseTime,
                CompletedAt = baseTime.AddSeconds(90),
            },
            new TestRun
            {
                Id = newer,
                BuildId = buildId,
                Status = TestStatus.Failed,
                FailureCode = "LEAK",
                CreatedAt = baseTime.AddHours(1),
                CompletedAt = baseTime.AddHours(1),
            },
            new TestRun
            {
                Id = newest,
                BuildId = buildId,
                Status = TestStatus.Running,
                CreatedAt = baseTime.AddHours(2),
            });
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{buildId}");

        var newestIndex = body.IndexOf($"<tr id=\"test-run-{newest}\">", StringComparison.Ordinal);
        var newerIndex = body.IndexOf($"<tr id=\"test-run-{newer}\">", StringComparison.Ordinal);
        var olderIndex = body.IndexOf($"<tr id=\"test-run-{older}\">", StringComparison.Ordinal);
        Assert.True(newestIndex >= 0 && newestIndex < newerIndex && newerIndex < olderIndex, "Test runs are not newest first.");

        var olderRow = Row(body, $"test-run-{older}");
        Assert.Contains("<td data-field=\"started\">2026-11-10 08:00:00 UTC</td>", olderRow);
        Assert.Contains("<td data-field=\"completed\">2026-11-10 08:01:30 UTC</td>", olderRow);
        Assert.Contains("<td data-field=\"duration\">1.5 min</td>", olderRow);

        var newerRow = Row(body, $"test-run-{newer}");
        Assert.Contains("<td data-field=\"failure-code\">LEAK</td>", newerRow);
        Assert.Contains("<td data-field=\"duration\">n/a</td>", newerRow);

        var newestRow = Row(body, $"test-run-{newest}");
        Assert.Contains("<td data-field=\"status\">Running</td>", newestRow);
        Assert.Contains("<td data-field=\"completed\">n/a</td>", newestRow);
        Assert.Contains("<td data-field=\"duration\">n/a</td>", newestRow);
    }

    [Fact]
    public async Task Board_and_column_fragment_link_each_card_to_its_detail_page()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);
        const string anchor =
            "<a id=\"card-link-10000000-0000-0000-0000-000000000001\" href=\"/Builds/10000000-0000-0000-0000-000000000001\">Q2 2026 Production Run</a>";

        var board = await client.GetStringAsync("/Board");
        var column = await client.GetStringAsync("/Board?handler=Column&status=Pending");

        Assert.Contains(anchor, board);
        Assert.Contains(anchor, column);
    }

    [Fact]
    public async Task Timeline_shows_seeded_error_and_failure_code()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{FailedBuildId}");

        Assert.Contains("<td data-field=\"error\">Voltage out of tolerance: 11.8V</td>", body);
        Assert.Contains("<td data-field=\"failure-code\">SENSOR_FAULT</td>", body);
        var partsAndRuns = body.IndexOf("<div id=\"parts-and-runs\">", StringComparison.Ordinal);
        var timeline = body.IndexOf("<section id=\"timeline\">", StringComparison.Ordinal);
        Assert.True(partsAndRuns >= 0 && timeline > partsAndRuns, "Timeline is not after parts and runs.");
    }

    [Fact]
    public async Task Build_without_history_shows_the_empty_text()
    {
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Pending);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{buildId}");

        Assert.Contains("<p id=\"timeline-empty\" class=\"empty\">No history</p>", body);
        Assert.DoesNotContain("id=\"timeline-entries\"", body);
    }

    [Fact]
    public async Task Long_history_shows_the_latest_200_rows_and_the_notice()
    {
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Running);
        var baseTime = new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);
        var rows = Enumerable.Range(0, 201)
            .Select(i => new WorkflowHistoryRecord
            {
                Id = Guid.NewGuid(),
                BuildId = buildId,
                WorkflowInstanceId = Guid.NewGuid(),
                ActivityName = "Build",
                EventType = "Started",
                OldStatus = "Pending",
                NewStatus = "Running",
                RecordedAt = baseTime.AddSeconds(i),
            })
            .ToArray();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
            db.WorkflowHistory.AddRange(rows);
            await db.SaveChangesAsync();
        }
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync($"/Builds/{buildId}");

        Assert.Contains("<p id=\"timeline-truncated\" class=\"empty\">Showing the latest 200 history rows.</p>", body);
        Assert.Equal(200, Regex.Matches(body, "<tr id=\"timeline-entry-").Count);
        Assert.Contains($"<tr id=\"timeline-entry-{rows[200].Id}\">", body);
        Assert.DoesNotContain($"<tr id=\"timeline-entry-{rows[0].Id}\">", body);
    }

    [Fact]
    public async Task Board_actions_appear_in_order_with_station_operator_and_na_elapsed()
    {
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Pending);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);
        var token = await AuthTestClient.FetchAntiforgeryTokenAsync(client, "/Board");

        using var move = await client.PostAsync(
            AuthTestClient.ChangeStatusPath, BoardDb.MoveForm(token, buildId, "Running", BoardModel.Stations[0]));
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        using var run = await client.PostAsync(
            AuthTestClient.SubmitTestRunPath, BoardDb.SubmitTestRunForm(token, buildId, "Failed", BoardModel.Stations[1], FailureCodes.Leak));
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);

        var body = await client.GetStringAsync($"/Builds/{buildId}");

        var timelineStart = body.IndexOf("<section id=\"timeline\">", StringComparison.Ordinal);
        Assert.True(timelineStart >= 0, "Timeline section not found.");
        var timeline = body[timelineStart..];
        Assert.Equal(new[] { "Build", "TestRun", "TestRun" }, Cells(timeline, "activity"));
        Assert.Equal(new[] { "Started", "Started", "Failed" }, Cells(timeline, "event"));
        Assert.Equal(new[] { "Pending to Running", "Pending to Running", "Running to Failed" }, Cells(timeline, "change"));
        Assert.Equal(new[] { "ASSEMBLY-1", "TEST-BAY-1", "TEST-BAY-1" }, Cells(timeline, "station"));
        Assert.Equal(new[] { AuthTestClient.AdminEmail, AuthTestClient.AdminEmail, AuthTestClient.AdminEmail }, Cells(timeline, "operator"));
        Assert.Equal(new[] { "n/a", "n/a", "LEAK" }, Cells(timeline, "failure-code"));
        Assert.Equal(new[] { "n/a", "n/a", "n/a" }, Cells(timeline, "elapsed"));
    }

    private static string DetailOpenTag(string buildId) =>
        $"<div id=\"build-detail\" hx-get=\"/Builds/{buildId}?handler=Live\" "
        + $"hx-trigger=\"sse:analytics-changed[detail.data.includes('{buildId}')], sse:resync, board:resync from:body\" "
        + "hx-swap=\"outerHTML\" hx-sync=\"this:replace\">";

    private static string[] Cells(string body, string field) =>
        Regex.Matches(body, $"<td data-field=\"{field}\">([^<]*)</td>")
            .Select(m => m.Groups[1].Value)
            .ToArray();

    private static string Row(string body, string rowId)
    {
        var match = Regex.Match(body, $"<tr id=\"{rowId}\">[\\s\\S]*?</tr>");
        Assert.True(match.Success, $"Row {rowId} not found.");
        return match.Value;
    }

    private async Task AddPartsAsync(Guid buildId, int count)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        for (var i = 0; i < count; i++)
        {
            db.Parts.Add(new Part
            {
                Id = Guid.NewGuid(),
                BuildId = buildId,
                Name = $"Bulk part {i:000}",
                SKU = $"SKU-BULK-{i:000}",
                Quantity = 1,
            });
        }
        await db.SaveChangesAsync();
    }

    private async Task AddTestRunsAsync(params TestRun[] runs)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        db.TestRuns.AddRange(runs);
        await db.SaveChangesAsync();
    }
}
