using System.Net;
using System.Text.Json;
using FactoryApp.Web;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FactoryApp.Web.Tests;

[Trait("Category", "Integration")]
public class EventsEndpointTests : IClassFixture<WebAppFactory>
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(40);

    private readonly WebAppFactory _factory;

    public EventsEndpointTests(WebAppFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Anonymous_stream_request_gets_401_without_location()
    {
        var client = AuthTestClient.CreateClient(_factory);

        using var response = await OpenStreamAsync(client, Budget);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Stream_has_headers_and_first_ping()
    {
        var client = await AuthTestClient.CreateAuthenticatedClientAsync(_factory);

        using var response = await OpenStreamAsync(client, Budget);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var cacheControl = response.Headers.CacheControl;
        Assert.NotNull(cacheControl);
        Assert.True(cacheControl.NoCache);
        Assert.True(cacheControl.NoTransform);
        Assert.False(cacheControl.NoStore);
        Assert.Equal("no", response.Headers.GetValues("X-Accel-Buffering").Single());
        Assert.Contains("event: ping", await ReadFrameAsync(reader, Budget));
    }

    [Fact]
    public async Task Published_event_arrives_with_name_id_and_build_id()
    {
        var client = await AuthTestClient.CreateAuthenticatedClientAsync(_factory);
        using var response = await OpenStreamAsync(client, Budget);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        await ReadFrameAsync(reader, Budget);
        var buildId = Guid.NewGuid();

        _factory.Services.GetRequiredService<IEventHub>().Publish(EventNames.AnalyticsChanged, buildId);
        var frame = await ReadFrameAsync(reader, Budget);

        Assert.Equal(3, frame.Count);
        Assert.Equal($"event: {EventNames.AnalyticsChanged}", frame[0]);
        Assert.Matches(@"^id: \d+$", frame[1]);
        using var data = JsonDocument.Parse(frame[2]["data: ".Length..]);
        Assert.Equal(buildId, data.RootElement.GetProperty("buildId").GetGuid());
    }

    [Fact]
    public async Task Idle_stream_sends_a_second_ping()
    {
        var client = await AuthTestClient.CreateAuthenticatedClientAsync(_factory);
        using var response = await OpenStreamAsync(client, Budget);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        await ReadFrameAsync(reader, Budget);

        var second = await ReadFrameAsync(reader, Budget);

        Assert.Contains("event: ping", second);
    }

    [Fact]
    public async Task Disconnect_returns_the_subscriber_count_to_zero()
    {
        var hub = _factory.Services.GetRequiredService<IEventHub>();
        Assert.True(await WaitForSubscriberCountAsync(hub, 0));
        var client = await AuthTestClient.CreateAuthenticatedClientAsync(_factory);

        var response = await OpenStreamAsync(client, Budget);
        using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync()))
        {
            await ReadFrameAsync(reader, Budget);
            Assert.Equal(1, hub.SubscriberCount);
        }
        response.Dispose();

        Assert.True(await WaitForSubscriberCountAsync(hub, 0));
    }

    [Fact]
    public async Task Application_stopping_ends_the_stream()
    {
        using var derived = _factory.WithWebHostBuilder(_ => { });
        var client = await AuthTestClient.CreateAuthenticatedClientAsync(derived);
        using var response = await OpenStreamAsync(client, Budget);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        await ReadFrameAsync(reader, Budget);

        derived.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

        Assert.Empty(await ReadFrameAsync(reader, Budget));
    }

    [Fact]
    public async Task Aged_cookie_is_not_renewed_by_the_stream()
    {
        var clock = new SettableClock();
        using var derived = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigure<CookieAuthenticationOptions>(
                CookieAuthenticationDefaults.AuthenticationScheme, o => o.TimeProvider = clock)));
        var client = await AuthTestClient.CreateAuthenticatedClientAsync(derived);
        clock.Now = clock.Now.AddHours(5);

        using var response = await OpenStreamAsync(client, Budget);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.True(response.Headers.CacheControl?.NoTransform == true);

        using var control = await client.GetAsync("/Board");
        Assert.Equal(HttpStatusCode.OK, control.StatusCode);
        Assert.True(control.Headers.Contains("Set-Cookie"));
    }

    private static async Task<HttpResponseMessage> OpenStreamAsync(HttpClient client, TimeSpan budget)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/events");
        request.Headers.Add("Accept", "text/event-stream");
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, new CancellationTokenSource(budget).Token);
    }

    private static async Task<List<string>> ReadFrameAsync(StreamReader reader, TimeSpan budget)
    {
        using var cts = new CancellationTokenSource(budget);
        var lines = new List<string>();
        while (await reader.ReadLineAsync(cts.Token) is { } line && line.Length > 0)
        {
            lines.Add(line);
        }
        return lines;
    }

    private static async Task<bool> WaitForSubscriberCountAsync(IEventHub hub, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (hub.SubscriberCount != expected)
        {
            if (DateTime.UtcNow > deadline) return false;
            await Task.Delay(50);
        }
        return true;
    }

    private sealed class SettableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
