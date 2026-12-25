using System.Threading.Channels;

namespace Ferry.Core;

/// <summary>
/// Hands reports to a listener on a background loop, in the order they were published: the publisher never waits
/// for the listener, and a throwing listener never reaches the publisher (or the next listener). Bounded (1024):
/// a listener that falls far behind loses the oldest reports; the newest still arrive. Reports only — nothing
/// published here may change what the caller does next.
/// </summary>
public sealed class EventPump<T>
{
    private readonly Channel<(T Item, Delegate Listener)> _items = Channel.CreateBounded<(T, Delegate)>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private int _started;

    /// <summary>Queues <paramref name="item"/> for <paramref name="listener"/> (the event's handler list, taken now).
    /// Returns at once; does nothing when nobody listens.</summary>
    public void Publish(T item, Delegate? listener)
    {
        if (listener == null) return;
        _items.Writer.TryWrite((item, listener));
        if (Interlocked.Exchange(ref _started, 1) == 0) _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        await foreach (var (item, listener) in _items.Reader.ReadAllAsync())
        {
            foreach (var one in listener.GetInvocationList())
            {
                try { ((Action<T>)one)(item); }
                catch (Exception) { /* a listener's bug must never reach the publisher or the next listener */ }
            }
        }
    }
}
