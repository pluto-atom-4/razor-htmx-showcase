using FactoryApp.Web;

namespace FactoryApp.Web.Tests;

public class EventHubTests
{
    [Fact]
    public async Task Publish_reaches_every_subscriber_with_the_same_id()
    {
        var hub = new EventHub();
        using var a = hub.Subscribe();
        using var b = hub.Subscribe();
        var buildId = Guid.NewGuid();

        hub.Publish(EventNames.AnalyticsChanged, buildId);

        var ea = await a.ReadAsync(FiveSeconds());
        var eb = await b.ReadAsync(FiveSeconds());
        Assert.NotNull(ea);
        Assert.NotNull(eb);
        Assert.Equal(ea.Id, eb.Id);
        Assert.Equal(EventNames.AnalyticsChanged, ea.Name);
        Assert.Equal(buildId, ea.BuildId);
    }

    [Fact]
    public async Task Slow_subscriber_does_not_block_others()
    {
        var hub = new EventHub();
        using var a = hub.Subscribe();
        using var b = hub.Subscribe();

        for (var i = 0; i < 100; i++)
        {
            hub.Publish(EventNames.AnalyticsChanged);
            var e = await a.ReadAsync(FiveSeconds());
            Assert.NotNull(e);
            Assert.NotEqual(EventNames.Resync, e.Name);
            Assert.Equal((long)i + 1, e.Id);
        }

        var overflowed = await b.ReadAsync(FiveSeconds());
        Assert.NotNull(overflowed);
        Assert.Equal(EventNames.Resync, overflowed.Name);
    }

    [Fact]
    public async Task Overflow_returns_resync_then_the_newest_events()
    {
        var hub = new EventHub();
        using var s = hub.Subscribe();
        var buildIds = Enumerable.Range(0, 33).Select(_ => Guid.NewGuid()).ToArray();

        for (var i = 0; i < 33; i++)
        {
            hub.Publish(EventNames.AnalyticsChanged, buildIds[i]);
        }

        var first = await s.ReadAsync(FiveSeconds());
        Assert.NotNull(first);
        Assert.Equal(EventNames.Resync, first.Name);

        for (var i = 1; i < 33; i++)
        {
            var e = await s.ReadAsync(FiveSeconds());
            Assert.NotNull(e);
            Assert.Equal((long)i + 1, e.Id);
            Assert.Equal(buildIds[i], e.BuildId);
        }
    }

    [Fact]
    public void Dispose_drops_the_count_and_publish_does_not_throw()
    {
        var hub = new EventHub();
        var s = hub.Subscribe();
        Assert.Equal(1, hub.SubscriberCount);

        s.Dispose();

        Assert.Equal(0, hub.SubscriberCount);
        Assert.Null(Record.Exception(() => hub.Publish(EventNames.Ping)));
    }

    [Fact]
    public async Task Complete_ends_reads_with_null_after_draining()
    {
        var hub = new EventHub();
        using var s = hub.Subscribe();
        hub.Publish(EventNames.Ping);
        hub.Publish(EventNames.Ping);

        hub.Complete();

        Assert.NotNull(await s.ReadAsync(FiveSeconds()));
        Assert.NotNull(await s.ReadAsync(FiveSeconds()));
        Assert.Null(await s.ReadAsync(FiveSeconds()));
    }

    [Fact]
    public async Task Subscribe_after_complete_reads_null()
    {
        var hub = new EventHub();
        hub.Complete();

        using var s = hub.Subscribe();

        Assert.Null(await s.ReadAsync(FiveSeconds()));
    }

    private static CancellationToken FiveSeconds() =>
        new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token;
}
