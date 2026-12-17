using System.Threading.Channels;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Viewer;

/// <summary>
/// The viewer's queue between the network reader and the decoder: frames and control messages (config, paused, bye)
/// in arrival order, bounded by frame count and bytes. A well-behaved host never gets near the caps (it sends a few
/// frames ahead of the acks); a broken or hostile one that ignores acks can't make the viewer hold more than the caps.
/// On overflow the queued frames are dropped (control messages stay), later frames are skipped until a keyframe, and a
/// single <see cref="Skipped"/> marker (only one unread at a time) tells the reader to ack through the skipped frames
/// and ask for a keyframe. Control messages are capped too: a host that floods them is broken and the stream ends.
/// </summary>
internal sealed class FrameInbox(int maxFrames = FrameInbox.DefaultMaxFrames, long maxBytes = FrameInbox.DefaultMaxBytes)
{
    public const int DefaultMaxFrames = 64;
    public const long DefaultMaxBytes = 48L << 20;
    /// <summary>Unread control messages (config, paused) beyond this mean a broken host: the stream ends.</summary>
    public const int MaxControl = 256;

    /// <summary>Frames were dropped: ack through <see cref="ThroughPts"/> (so the host keeps sending) and request a keyframe.</summary>
    public sealed class Skipped(long throughPts)
    {
        public long ThroughPts { get; internal set; } = throughPts;
    }

    private readonly Lock _gate = new();
    private readonly LinkedList<object> _items = new();
    private TaskCompletionSource? _waiter;
    private Exception? _completedWith;
    private bool _completed, _awaitKey;
    private Skipped? _openMarker;

    public int QueuedFrames { get; private set; }
    public long QueuedBytes { get; private set; }
    public int DroppedFrames { get; private set; }
    public int QueuedControl { get; private set; }

    public void Write(ScreenMessage m)
    {
        TaskCompletionSource? wake;
        lock (_gate)
        {
            if (_completed) return;
            if (m is Frame f)
            {
                if (_awaitKey && !f.Key) Skip(f.PtsMs);
                else
                {
                    _awaitKey = false;
                    _items.AddLast(f);
                    QueuedFrames++;
                    QueuedBytes += f.Data.Length;
                    if (QueuedFrames > maxFrames || QueuedBytes > maxBytes) Overflow();
                }
            }
            else if (QueuedControl >= MaxControl)
            {
                (_completed, _completedWith) = (true, new ScreenProtocolException("The host sent more control messages than the viewer can hold."));
            }
            else
            {
                _items.AddLast(m);
                QueuedControl++;
            }
            (wake, _waiter) = (_waiter, null);
        }
        wake?.TrySetResult();
    }

    /// <summary>Drops every queued frame (they depend on each other), keeps control messages, waits for a keyframe.</summary>
    private void Overflow()
    {
        long through = 0;
        for (var node = _items.First; node != null;)
        {
            var next = node.Next;
            if (node.Value is Frame f)
            {
                through = Math.Max(through, f.PtsMs);
                _items.Remove(node);
                DroppedFrames++;
            }
            node = next;
        }
        (QueuedFrames, QueuedBytes, _awaitKey) = (0, 0, true);
        Skip(through, counted: true);
    }

    private void Skip(long pts, bool counted = false)
    {
        if (!counted) DroppedFrames++;
        if (_openMarker != null) _openMarker.ThroughPts = Math.Max(_openMarker.ThroughPts, pts);
        else _items.AddLast(_openMarker = new Skipped(pts));
    }

    public bool TryRead(out object item)
    {
        lock (_gate) return TryTake(out item);
    }

    private bool TryTake(out object item)
    {
        if (_items.First is not { } first) { item = null!; return false; }
        _items.RemoveFirst();
        item = first.Value;
        if (item is Frame f) { QueuedFrames--; QueuedBytes -= f.Data.Length; }
        else if (item is ScreenMessage) QueuedControl--;
        if (ReferenceEquals(item, _openMarker)) _openMarker = null;
        return true;
    }

    /// <summary>The next item; throws <see cref="ChannelClosedException"/> (with the completion error inside) once
    /// completed and empty.</summary>
    public async ValueTask<object> ReadAsync(CancellationToken ct)
    {
        while (true)
        {
            Task wait;
            lock (_gate)
            {
                if (TryTake(out var item)) return item;
                if (_completed) throw new ChannelClosedException(_completedWith);
                _waiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = _waiter.Task;
            }
            await wait.WaitAsync(ct);
        }
    }

    public void Complete(Exception? error = null)
    {
        TaskCompletionSource? wake;
        lock (_gate)
        {
            if (_completed) return;
            (_completed, _completedWith) = (true, error);
            (wake, _waiter) = (_waiter, null);
        }
        wake?.TrySetResult();
    }
}
