using System.Data.Common;
using System.Net;
using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Pages;
using FactoryApp.Web.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryApp.Web.Tests;

[Trait("Category", "Integration")]
public class ParetoPartialTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private const string ParetoOpenTag =
        "<div id=\"pareto\" class=\"pareto\" hx-get=\"/Board?handler=Pareto\" "
        + "hx-trigger=\"sse:analytics-changed, sse:resync, board:resync from:body\" "
        + "hx-swap=\"outerHTML\" hx-sync=\"this:replace\">";

    [Fact]
    public async Task Empty_database_renders_the_empty_state()
    {
        await ClearAsync();
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync("/Board?handler=Pareto");

        Assert.Contains("<p id=\"pareto-empty\">No failed test runs.</p>", body);
        Assert.DoesNotContain("<table", body);
    }

    [Fact]
    public async Task Rows_show_counts_shares_and_order()
    {
        await ClearAsync();
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Complete);
        for (var i = 0; i < 3; i++)
        {
            await AddTestRunAsync(buildId, TestStatus.Failed, FailureCodes.Leak);
        }
        for (var i = 0; i < 2; i++)
        {
            await AddTestRunAsync(buildId, TestStatus.Failed, "TIMEOUT");
        }
        await AddTestRunAsync(buildId, TestStatus.Failed, null);
        await AddTestRunAsync(buildId, TestStatus.Passed, null);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync("/Board?handler=Pareto");

        Assert.Contains("<th scope=\"row\">LEAK</th>", body);
        Assert.Contains("<td id=\"pareto-count-LEAK\">3</td>", body);
        Assert.Contains("<td id=\"pareto-share-LEAK\">50%</td>", body);
        Assert.Contains("<td id=\"pareto-cumulative-LEAK\">50%</td>", body);
        Assert.Contains("<td id=\"pareto-count-TIMEOUT\">2</td>", body);
        Assert.Contains("<td id=\"pareto-share-TIMEOUT\">33%</td>", body);
        Assert.Contains("<td id=\"pareto-cumulative-TIMEOUT\">83%</td>", body);
        Assert.Contains("<td id=\"pareto-count-UNKNOWN\">1</td>", body);
        Assert.Contains("<td id=\"pareto-share-UNKNOWN\">17%</td>", body);
        Assert.Contains("<td id=\"pareto-cumulative-UNKNOWN\">100%</td>", body);

        var leak = body.IndexOf("id=\"pareto-row-LEAK\"", StringComparison.Ordinal);
        var timeout = body.IndexOf("id=\"pareto-row-TIMEOUT\"", StringComparison.Ordinal);
        var unknown = body.IndexOf("id=\"pareto-row-UNKNOWN\"", StringComparison.Ordinal);
        Assert.True(leak >= 0 && timeout > leak && unknown > timeout, "Pareto rows are not in count order.");
    }

    [Fact]
    public async Task Board_renders_pareto_inside_the_event_source()
    {
        await ClearAsync();
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        var body = await client.GetStringAsync("/Board");

        Assert.Contains(ParetoOpenTag, body);
        var live = body.IndexOf("<div id=\"board-live\" hx-ext=\"sse\" sse-connect=\"/events\">", StringComparison.Ordinal);
        var cards = body.IndexOf("id=\"phase-cards\"", StringComparison.Ordinal);
        var pareto = body.IndexOf("<div id=\"pareto\" ", StringComparison.Ordinal);
        var pending = body.IndexOf("id=\"column-Pending\"", StringComparison.Ordinal);
        Assert.True(live >= 0, "Board does not connect to /events.");
        Assert.True(cards > live, "Phase cards are not inside the event source.");
        Assert.True(pareto > cards, "Pareto is not after the phase cards.");
        Assert.True(pending > pareto, "Pareto is not before the columns.");
    }

    [Fact]
    public async Task Pareto_reflects_a_new_failed_test_run()
    {
        await ClearAsync();
        var running = await BoardDb.AddBuildAsync(factory, BuildStatus.Running);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);
        var before = await client.GetStringAsync("/Board?handler=Pareto");
        Assert.Contains("id=\"pareto-empty\"", before);
        var token = await AuthTestClient.FetchAntiforgeryTokenAsync(client, "/Board");

        using var response = await client.PostAsync(
            AuthTestClient.SubmitTestRunPath,
            BoardDb.SubmitTestRunForm(token, running, "Failed", BoardModel.Stations[0], FailureCodes.Leak));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await client.GetStringAsync("/Board?handler=Pareto");
        Assert.Contains("<td id=\"pareto-count-LEAK\">1</td>", body);
        Assert.Contains("<td id=\"pareto-share-LEAK\">100%</td>", body);
    }

    [Fact]
    public async Task Board_still_renders_when_the_pareto_query_fails()
    {
        await ClearAsync();
        var interceptor = new FailParetoQuery();
        using var broken = factory.WithWebHostBuilder(b =>
            b.ConfigureTestServices(s => s.ConfigureDbContext<FactoryDbContext>(o => o.AddInterceptors(interceptor))));
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(broken);

        using var response = await client.GetAsync("/Board");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"column-Pending\"", body);
        Assert.Contains("id=\"pending-count\"", body);
        Assert.Contains("Failure data unavailable.", body);
        Assert.Contains("hx-get=\"/Board?handler=Pareto\"", body);
        Assert.DoesNotContain("id=\"pareto-empty\"", body);
        Assert.Equal(1, interceptor.Hits);
    }

    [Fact]
    public async Task Anonymous_htmx_pareto_get_gets_401_with_hx_redirect()
    {
        using var client = AuthTestClient.CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/Board?handler=Pareto");
        request.Headers.Add("HX-Request", "true");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("HX-Redirect", out var values), "HX-Redirect header missing.");
        Assert.StartsWith($"{AuthTestClient.LoginPath}?ReturnUrl=", Assert.Single(values));
    }

    private sealed class FailParetoQuery : DbCommandInterceptor
    {
        public int Hits;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(ParetoService.QueryTag, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref Hits);
                throw new InvalidOperationException("Pareto query failed on purpose.");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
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

    private async Task AddTestRunAsync(Guid buildId, TestStatus status, string? failureCode = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
        db.TestRuns.Add(new TestRun
        {
            Id = Guid.NewGuid(),
            BuildId = buildId,
            Status = status,
            FailureCode = failureCode,
        });
        await db.SaveChangesAsync();
    }
}
