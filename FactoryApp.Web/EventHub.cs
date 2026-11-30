using System.Collections.Concurrent;
using System.Threading.Channels;
using FactoryApp.Domain.Entities;

namespace FactoryApp.Web;

public sealed record ServerEvent(long Id, string Name, Guid? BuildId, DateTime Timestamp);

public static class EventNames
{
    public const string AnalyticsChanged = "analytics-changed";
    public const string Resync = "resync";
    public const string Ping = "ping";

    public static string Column(BuildStatus status) => $"column-{status}";
}

public interface IEventHub
{
    int SubscriberCount { get; }
    EventSubscription Subscribe();
    ServerEvent Create(string name, Guid? buildId = null);
    void Publish(string name, Guid? buildId = null);
    void Complete();
}

public sealed class EventHub : IEventHub
{
    public const int Capacity = 32;

    private readonly ConcurrentDictionary<Guid, EventSubscription> _subscribers = new();
    private long _lastId;
    private volatile bool _completed;

    public int SubscriberCount => _subscribers.Count;

    public EventSubscription Subscribe()
    {
        var subscription = new EventSubscription(this);
        _subscribers[subscription.Id] = subscription;
        if (_completed) subscription.Close();
        return subscription;
    }

    public ServerEvent Create(string name, Guid? buildId = null) =>
        new(Interlocked.Increment(ref _lastId), name, buildId, DateTime.UtcNow);

    public void Publish(string name, Guid? buildId = null)
    {
        var e = Create(name, buildId);
        foreach (var subscriber in _subscribers.Values)
        {
            subscriber.Write(e);
        }
    }

    public void Complete()
    {
        _completed = true;
        foreach (var subscriber in _subscribers.Values)
        {
            subscriber.Close();
        }
    }

    internal void Remove(Guid id) => _subscribers.TryRemove(id, out _);
}

public sealed class EventSubscription : IDisposable
{
    private readonly EventHub _hub;
    private readonly Channel<ServerEvent> _channel;
    private int _dropped;

    internal EventSubscription(EventHub hub)
    {
        _hub = hub;
        _channel = Channel.CreateBounded<ServerEvent>(
            new BoundedChannelOptions(EventHub.Capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            },
            _ => Interlocked.Exchange(ref _dropped, 1));
    }

    internal Guid Id { get; } = Guid.NewGuid();

    public async ValueTask<ServerEvent?> ReadAsync(CancellationToken ct)
    {
        while (true)
        {
            // Checked before every read so the resync precedes the surviving events it stands for.
            if (Interlocked.Exchange(ref _dropped, 0) == 1) return _hub.Create(EventNames.Resync);
            if (_channel.Reader.TryRead(out var next)) return next;
            if (!await _channel.Reader.WaitToReadAsync(ct)) return null;
        }
    }

    internal void Write(ServerEvent e) => _channel.Writer.TryWrite(e);

    internal void Close() => _channel.Writer.TryComplete();

    public void Dispose()
    {
        _hub.Remove(Id);
        Close();
    }
}
