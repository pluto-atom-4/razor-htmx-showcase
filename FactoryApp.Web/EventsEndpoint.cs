using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace FactoryApp.Web;

public static class EventsEndpoint
{
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    public static IEndpointRouteBuilder MapEvents(this IEndpointRouteBuilder app)
    {
        app.MapGet("/events", HandleAsync);
        return app;
    }

    private static async Task HandleAsync(HttpContext context, IEventHub hub, IHostApplicationLifetime lifetime)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        using var subscription = hub.Subscribe();

        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache, no-transform";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        context.Features.GetRequiredFeature<IHttpResponseBodyFeature>().DisableBuffering();

        try
        {
            ServerEvent? message = hub.Create(EventNames.Ping);
            while (message is not null && !stop.IsCancellationRequested)
            {
                var json = JsonSerializer.Serialize(new { buildId = message.BuildId, timestamp = message.Timestamp });
                await context.Response.WriteAsync($"event: {message.Name}\nid: {message.Id}\ndata: {json}\n\n", stop.Token);
                await context.Response.Body.FlushAsync(stop.Token);

                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                wait.CancelAfter(Heartbeat);
                try { message = await subscription.ReadAsync(wait.Token); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { message = hub.Create(EventNames.Ping); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }
}
