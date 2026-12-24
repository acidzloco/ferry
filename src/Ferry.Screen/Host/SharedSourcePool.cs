using System.Threading.Channels;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Host;

/// <summary>One item fanned out from a shared capture/encoder session to each subscribed viewer.</summary>
public readonly record struct SourceEvent(EncodedFrame? Frame, bool SourceClosed, bool ScreenLocked);

/// <summary>
/// Shared capture/encoder fan-out keyed by <see cref="ScreenScope.SourceId"/> (not connection ID).
/// Multiple viewers watching the same monitor or app window share one encode pass. A source starts lazily on
/// subscriber transition <c>0 -&gt; 1</c> and tears down immediately when its subscriber count drops back to <c>0</c>.
/// </summary>
public sealed class SharedSourcePool(Func<IScreenSource> sourceFactory)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SharedEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Number of currently running capture/encoder pipelines.</summary>
    public int ActiveSourceCount { get { lock (_gate) return _entries.Count; } }

    /// <summary>Current subscriber count for a given <paramref name="sourceId"/>.</summary>
    public int SubscriberCount(string sourceId)
    {
        lock (_gate) return _entries.TryGetValue(sourceId, out var e) ? e.SubscriberCount : 0;
    }

    /// <summary>
    /// Subscribes a viewer to <paramref name="scope"/>. If another viewer is already watching the same
    /// <see cref="ScreenScope.SourceId"/>, both share the same <see cref="IScreenSource"/> and a keyframe is requested
    /// for the joining viewer. Otherwise a fresh source is started lazily.
    /// </summary>
    public SourceLease Subscribe(ScreenScope scope, int initialBitrate)
    {
        var key = scope.SourceId;
        SharedEntry entry;
        bool joinedExisting;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing) && !existing.IsStopped)
            {
                entry = existing;
                joinedExisting = true;
            }
            else
            {
                // Start lazily outside or inside gate: keep creation serialized per sourceId to avoid duplicate starts.
                var source = sourceFactory();
                VideoConfig config;
                try
                {
                    config = source.Start(scope, initialBitrate);
                }
                catch
                {
                    try { source.Stop(); } catch { /* never started */ }
                    throw;
                }
                entry = new SharedEntry(this, key, scope, source, config, initialBitrate);
                _entries[key] = entry;
                joinedExisting = false;
            }
            var lease = entry.AddSubscriber(initialBitrate);
            if (joinedExisting) entry.RequestKeyframe();
            else entry.StartPump();
            return lease;
        }
    }

    private void ReleaseEntry(SharedEntry entry)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry))
                _entries.Remove(entry.Key);
        }
    }

    /// <summary>A single viewer's subscription to a shared <see cref="IScreenSource"/>.</summary>
    public sealed class SourceLease : IDisposable
    {
        private readonly SharedEntry _entry;
        private readonly Subscriber _subscriber;
        private int _disposed;

        internal SourceLease(SharedEntry entry, Subscriber subscriber)
        {
            _entry = entry;
            _subscriber = subscriber;
        }

        public ScreenScope Scope => _entry.Scope;
        public string SourceId => _entry.Key;
        public VideoConfig Config => _entry.Config;
        public bool ScreenLocked => _entry.ScreenLocked;
        public bool SourceClosed => _entry.SourceClosed;

        public ValueTask<SourceEvent> NextAsync(CancellationToken ct) => _entry.ReadNextAsync(_subscriber, ct);

        public void RequestKeyframe() => _entry.RequestKeyframe();

        public void SetBitrate(int bps) => _entry.UpdateBitrate(_subscriber, bps);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            _entry.RemoveSubscriber(_subscriber);
        }
    }

    internal sealed class Subscriber(int bitrate)
    {
        public int Bitrate = bitrate;
        public Channel<SourceEvent> Channel { get; } = System.Threading.Channels.Channel.CreateBounded<SourceEvent>(
            new BoundedChannelOptions(2) { SingleWriter = true, SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });

        public void Push(SourceEvent ev) => Channel.Writer.TryWrite(ev);

        public ValueTask<SourceEvent> ReadAsync(CancellationToken ct) => Channel.Reader.ReadAsync(ct);

        public bool HasRoom => Channel.Reader.Count < 2;
    }

    internal sealed class SharedEntry(SharedSourcePool pool, string key, ScreenScope scope, IScreenSource source, VideoConfig config, int initialBitrate)
    {
        private readonly Lock _subGate = new();
        private readonly List<Subscriber> _subscribers = [];
        private readonly CancellationTokenSource _stop = new();
        private int _currentBitrate = initialBitrate;
        private volatile bool _stopped;
        private Task? _pump;

        public string Key { get; } = key;
        public ScreenScope Scope { get; } = scope;
        public VideoConfig Config { get; } = config;
        public bool IsStopped => _stopped;
        public bool ScreenLocked => !_stopped && source.ScreenLocked;
        public bool SourceClosed => source.SourceClosed;
        public int SubscriberCount { get { lock (_subGate) return _subscribers.Count; } }

        public SourceLease AddSubscriber(int bitrate)
        {
            var sub = new Subscriber(bitrate);
            lock (_subGate)
            {
                _subscribers.Add(sub);
                RecalcBitrateLocked();
            }
            NotifyRoom();
            return new SourceLease(this, sub);
        }

        public void StartPump() => _pump = Task.Run(PumpLoopAsync);

        public void RequestKeyframe()
        {
            if (!_stopped)
            {
                try { source.RequestKeyframe(); } catch { /* stopping */ }
            }
        }

        public void UpdateBitrate(Subscriber sub, int bps)
        {
            int? changed = null;
            lock (_subGate)
            {
                sub.Bitrate = bps;
                changed = RecalcBitrateLocked();
            }
            if (changed is { } next && !_stopped)
            {
                try { source.SetBitrate(next); } catch { /* stopping */ }
            }
        }

        private int? RecalcBitrateLocked()
        {
            if (_subscribers.Count == 0) return null;
            // Conservative fan-out: match the lowest subscriber bitrate so a slow phone doesn't stall behind a LAN PC.
            var min = _subscribers.Min(s => s.Bitrate);
            if (min == _currentBitrate) return null;
            _currentBitrate = min;
            return min;
        }

        public void RemoveSubscriber(Subscriber sub)
        {
            bool last;
            lock (_subGate)
            {
                _subscribers.Remove(sub);
                sub.Channel.Writer.TryComplete();
                last = _subscribers.Count == 0;
                if (!last)
                {
                    if (RecalcBitrateLocked() is { } next && !_stopped)
                    {
                        try { source.SetBitrate(next); } catch { /* best effort */ }
                    }
                }
            }
            if (!last) return;
            // Zero subscribers -> tear down immediately and remove from pool.
            _stopped = true;
            pool.ReleaseEntry(this);
            _stop.Cancel();
            try { source.Stop(); } catch { /* best effort */ }
            if (_pump != null)
            {
                try { _pump.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* best effort */ }
            }
            _stop.Dispose();
            _roomSignal.Dispose();
        }

        private readonly SemaphoreSlim _roomSignal = new(0, 1);

        public async ValueTask<SourceEvent> ReadNextAsync(Subscriber sub, CancellationToken ct)
        {
            var ev = await sub.ReadAsync(ct).ConfigureAwait(false);
            if (_roomSignal.CurrentCount == 0)
            {
                try { _roomSignal.Release(); } catch (SemaphoreFullException) { }
            }
            return ev;
        }

        public void NotifyRoom()
        {
            if (_roomSignal.CurrentCount == 0)
            {
                try { _roomSignal.Release(); } catch (SemaphoreFullException) { }
            }
        }

        private bool AnySubscriberHasRoom()
        {
            lock (_subGate)
            {
                foreach (var s in _subscribers)
                    if (s.HasRoom) return true;
                return false;
            }
        }

        private async Task PumpLoopAsync()
        {
            var ct = _stop.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    // Avoid spinning when every subscriber's buffer is full (e.g. single slow viewer or unpaced fake source).
                    while (!ct.IsCancellationRequested && !AnySubscriberHasRoom())
                        await _roomSignal.WaitAsync(50, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;
                    var frame = await source.NextAsync(ct).ConfigureAwait(false);
                    var closed = source.SourceClosed;
                    var locked = source.ScreenLocked;
                    var ev = new SourceEvent(frame, closed, locked);
                    Broadcast(ev);
                    if (closed) break;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!ct.IsCancellationRequested) Broadcast(new SourceEvent(null, source.SourceClosed, source.ScreenLocked));
            }
        }

        private void Broadcast(SourceEvent ev)
        {
            lock (_subGate)
            {
                foreach (var s in _subscribers)
                    s.Push(ev);
            }
        }
    }
}
