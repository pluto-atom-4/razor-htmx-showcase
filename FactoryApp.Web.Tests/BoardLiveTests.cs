using System.Net;
using System.Text.RegularExpressions;
using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Pages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryApp.Web.Tests;

[Trait("Category", "Integration")]
public class BoardLiveTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private static readonly string Station = BoardModel.Stations[0];

    [Fact]
    public async Task Applied_move_publishes_three_events_after_commit()
    {
        var spy = new SpyHub(factory.Services);
        using var spied = WithSpy(spy);
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Pending);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(spied);
        var token = await AuthTestClient.FetchAntiforgeryTokenAsync(client, "/Board");

        using var response = await client.PostAsync(
            AuthTestClient.ChangeStatusPath, BoardDb.MoveForm(token, buildId, "Running", Station));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            new[]
            {
                new Observation("column-Pending", buildId, BuildStatus.Running, 1),
                new Observation("column-Running", buildId, BuildStatus.Running, 1),
                new Observation("analytics-changed", buildId, BuildStatus.Running, 1),
            },
            spy.Published);
    }

    [Fact]
    public async Task Applied_test_run_publishes_two_events_after_commit()
    {
        var spy = new SpyHub(factory.Services);
        using var spied = WithSpy(spy);
        var buildId = await BoardDb.AddBuildAsync(factory, BuildStatus.Running);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(spied);
        var token = await AuthTestClient.FetchAntiforgeryTokenAsync(client, "/Board");

        using var response = await client.PostAsync(
            AuthTestClient.SubmitTestRunPath, BoardDb.SubmitTestRunForm(token, buildId, "Passed", Station, null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            new[]
            {
                new Observation("column-Running", buildId, BuildStatus.Running, 2),
                new Observation("analytics-changed", buildId, BuildStatus.Running, 2),
            },
            spy.Published);
    }

    [Fact]
    public async Task Rejected_requests_publish_nothing()
    {
        var spy = new SpyHub(factory.Services);
        using var spied = WithSpy(spy);
        var pending = await BoardDb.AddBuildAsync(factory, BuildStatus.Pending);
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(spied);
        var token = await AuthTestClient.FetchAntiforgeryTokenAsync(client, "/Board");

        using var unknownBuild = await client.PostAsync(
            AuthTestClient.ChangeStatusPath, BoardDb.MoveForm(token, Guid.NewGuid(), "Running", Station));
        using var completeMove = await client.PostAsync(
            AuthTestClient.ChangeStatusPath, BoardDb.MoveForm(token, pending, "Complete", Station));
        using var unknownStation = await client.PostAsync(
            AuthTestClient.ChangeStatusPath, BoardDb.MoveForm(token, pending, "Running", "NOPE-9"));
        using var testRunOnPending = await client.PostAsync(
            AuthTestClient.SubmitTestRunPath, BoardDb.SubmitTestRunForm(token, pending, "Passed", Station, null));

        Assert.Equal(HttpStatusCode.NotFound, unknownBuild.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, completeMove.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownStation.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, testRunOnPending.StatusCode);
        Assert.Empty(spy.Published);
    }

    [Fact]
    public async Task Board_connects_to_events_and_columns_carry_triggers()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);
        var body = await client.GetStringAsync("/Board");

        var connect = body.IndexOf(
            "<div id=\"board-live\" hx-ext=\"sse\" sse-connect=\"/events\">", StringComparison.Ordinal);
        Assert.True(connect >= 0, "Board does not connect to /events.");
        Assert.True(connect < body.IndexOf("id=\"column-Pending\"", StringComparison.Ordinal));
        foreach (var status in Enum.GetValues<BuildStatus>())
        {
            var section = HtmlAssert.Section(body, status.ToString());
            Assert.Contains($"hx-get=\"/Board?handler=Column&status={status}\"", section);
            Assert.Contains($"hx-trigger=\"sse:column-{status}, sse:resync, board:resync from:body\"", section);
            Assert.Contains("hx-swap=\"outerHTML\"", section);
            Assert.Contains("hx-sync=\"this:replace\"", section);
            Assert.Contains("hx-disinherit=\"hx-sync\"", section);
        }
    }

    [Fact]
    public async Task Column_handler_returns_one_section_without_oob()
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        using var response = await client.GetAsync("/Board?handler=Column&status=Running");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(1, Regex.Matches(body, "<section").Count);
        Assert.Contains("id=\"column-Running\"", body);
        Assert.DoesNotContain("hx-swap-oob", body);
    }

    [Theory]
    [InlineData("Nope")]
    [InlineData("1")]
    public async Task Column_handler_rejects_unknown_status(string status)
    {
        using var client = await AuthTestClient.CreateAuthenticatedClientAsync(factory);

        using var response = await client.GetAsync($"/Board?handler=Column&status={status}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("class=\"error\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Anonymous_htmx_column_get_gets_401_with_hx_redirect()
    {
        using var client = AuthTestClient.CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/Board?handler=Column&status=Pending");
        request.Headers.Add("HX-Request", "true");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("HX-Redirect", out var values), "HX-Redirect header missing.");
        Assert.StartsWith($"{AuthTestClient.LoginPath}?ReturnUrl=", Assert.Single(values));
    }

    private WebApplicationFactory<Program> WithSpy(SpyHub spy) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IEventHub>(spy)));

    private sealed record Observation(string Name, Guid? BuildId, BuildStatus Status, int HistoryRows);

    private sealed class SpyHub(IServiceProvider services) : IEventHub
    {
        public List<Observation> Published { get; } = [];

        public int SubscriberCount => 0;

        public EventSubscription Subscribe() => throw new NotSupportedException();

        public ServerEvent Create(string name, Guid? buildId = null) => throw new NotSupportedException();

        public void Publish(string name, Guid? buildId = null)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FactoryDbContext>();
            var status = db.Builds.AsNoTracking()
                .Where(b => b.Id == buildId)
                .Select(b => b.Status)
                .Single();
            var rows = db.WorkflowHistory.AsNoTracking().Count(h => h.BuildId == buildId);
            Published.Add(new Observation(name, buildId, status, rows));
        }

        public void Complete() { }
    }
}
