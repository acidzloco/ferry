using System.Threading.Channels;

namespace Ferry.Core;

/// <summary>
/// Hands reports to a listener on a background loop, in the order they were published: the publisher never waits
/// for the listener, and a throwing listener never reaches the publisher (or the next listener). Bounded (1024):
/// a listener that falls far behind loses the oldest reports; the newest still arrive. The loop only lives while
/// there is something to deliver, so a finished owner (a closed queue, a stopped server) leaves no task behind.
/// Reports only — nothing published here may change what the caller does next.
/// </summary>
public sealed class EventPump<T>
{
    private readonly Channel<(T Item, Delegate Listener)> _items = Channel.CreateBounded<(T, Delegate)>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest });
    private int _running;

    /// <summary>Queues <paramref name="item"/> for <paramref name="listener"/> (the event's handler list, taken now).
    /// Returns at once; does nothing when nobody listens.</summary>
    public void Publish(T item, Delegate? listener)
    {
        if (listener == null) return;
        _items.Writer.TryWrite((item, listener));
        if (Interlocked.CompareExchange(ref _running, 1, 0) == 0) _ = Task.Run(Loop);
    }

    private void Loop()
    {
        while (true)
        {
            while (_items.Reader.TryRead(out var next)) Deliver(next);
            Interlocked.Exchange(ref _running, 0); // a full fence: the look at the queue below must not come first
            // Something written between the last TryRead and _running = 0 saw a running loop and left the work
            // here: pick it up again (exactly one of the two starts the loop again).
            if (!_items.Reader.TryPeek(out _) || Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        }
    }

    private static void Deliver((T Item, Delegate Listener) next)
    {
        foreach (var one in next.Listener.GetInvocationList())
        {
            try { ((Action<T>)one)(next.Item); }
            catch (Exception) { /* a listener's bug must never reach the publisher or the next listener */ }
        }
    }
}
