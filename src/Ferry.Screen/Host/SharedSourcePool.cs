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
public sealed class SharedSourcePool(Func<IScreenSource> sourceFactory, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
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
        lock (_gate)
        {
            // An entry that is ending (its last viewer left, or its capture died) takes nobody new.
            if (_entries.TryGetValue(key, out var existing) && existing.AddSubscriber(initialBitrate) is { } joined)
            {
                joined.AgeMs = existing.AgeMs;
                existing.RequestKeyframe();
                return joined;
            }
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
            var entry = new SharedEntry(this, key, scope, source, config, initialBitrate);
            _entries[key] = entry;
            var lease = entry.AddSubscriber(initialBitrate)!; // new: not ending yet
            entry.StartPump();
            return lease;
        }
    }

    /// <summary>Stops every running capture; whoever subscribes next gets a fresh one, never an old one. Then tells the
    /// viewers (<paramref name="ended"/>), and only after that closes the old queues, so a viewer whose queue closes knows why.</summary>
    public void EndAll(Action ended)
    {
        List<Subscriber> waiting = [];
        lock (_gate)
        {
            foreach (var entry in _entries.Values.ToList()) waiting.AddRange(entry.End());
        }
        ended();
        foreach (var s in waiting) s.Channel.Writer.TryComplete();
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

        /// <summary>How long the capture had been running when this viewer joined (0 = started for them). Its pictures
        /// are stamped from its own start, not from the viewer's.</summary>
        public long AgeMs { get; internal set; }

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
        /// <summary>Pictures kept for a viewer that is a moment behind the others.</summary>
        private const int Buffer = 6;

        public int Bitrate = bitrate;
        /// <summary>A picture was skipped: the ones after it can't be decoded until the next keyframe.</summary>
        private bool _needKey;
        public Channel<SourceEvent> Channel { get; } = System.Threading.Channels.Channel.CreateBounded<SourceEvent>(
            new BoundedChannelOptions(Buffer) { SingleWriter = true, SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

        /// <summary>Returns true when this viewer has room again and waits for a keyframe.</summary>
        public bool Push(SourceEvent ev)
        {
            if (_needKey && ev.Frame is { Key: false }) return HasRoom;
            if (Channel.Writer.TryWrite(ev))
            {
                if (ev.Frame is { Key: true }) _needKey = false;
            }
            else if (ev.Frame != null) _needKey = true;
            return false;
        }

        public ValueTask<SourceEvent> ReadAsync(CancellationToken ct) => Channel.Reader.ReadAsync(ct);

        public bool HasRoom => Channel.Reader.Count < 2;
    }

    internal sealed class SharedEntry(SharedSourcePool pool, string key, ScreenScope scope, IScreenSource source, VideoConfig config, int initialBitrate)
    {
        private readonly Lock _subGate = new();
        private readonly List<Subscriber> _subscribers = [];
        private readonly CancellationTokenSource _stop = new();
        private int _currentBitrate = initialBitrate;
        private volatile bool _stopped; // set under _subGate
        private volatile bool _sourceClosed;
        private int _sourceStopped;
        private long _keyAskedMs = long.MinValue / 2;
        private Task? _pump;

        private readonly long _startedAt = pool._time.GetTimestamp();
        public long AgeMs => (long)pool._time.GetElapsedTime(_startedAt).TotalMilliseconds;

        public string Key { get; } = key;
        public ScreenScope Scope { get; } = scope;
        public VideoConfig Config { get; } = config;
        public bool ScreenLocked => !_stopped && source.ScreenLocked;
        public bool SourceClosed => _sourceClosed || (!_stopped && source.SourceClosed);
        public int SubscriberCount { get { lock (_subGate) return _subscribers.Count; } }

        /// <summary>Null when this capture is ending.</summary>
        public SourceLease? AddSubscriber(int bitrate)
        {
            var sub = new Subscriber(bitrate);
            lock (_subGate)
            {
                if (_stopped) return null;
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
                last = _subscribers.Count == 0 && !_stopped;
                if (last) _stopped = true;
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
            pool.ReleaseEntry(this);
            _stop.Cancel();
            StopSource();
            if (_pump != null)
            {
                try { _pump.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* best effort */ }
            }
        }

        private void StopSource()
        {
            if (Interlocked.Exchange(ref _sourceStopped, 1) == 1) return;
            try { source.Stop(); } catch { /* best effort */ }
        }

        /// <summary>Stops this capture now and returns the viewers whose queues are still to be closed. Call with the pool's gate held.</summary>
        public List<Subscriber> End()
        {
            List<Subscriber> waiting;
            lock (_subGate)
            {
                if (_stopped) return [];
                _stopped = true;
                waiting = [.. _subscribers];
            }
            _stop.Cancel();
            StopSource();
            pool.ReleaseEntry(this);
            return waiting;
        }

        /// <summary>The capture ended by itself (its window closed, or it failed): every viewer's queue is closed, so nobody
        /// waits for pictures that never come, and the next one to ask gets a fresh capture.</summary>
        private void EndForAll()
        {
            lock (_subGate)
            {
                if (_stopped) return;
                try { _sourceClosed = source.SourceClosed; } catch { /* it failed */ }
                _stopped = true;
                foreach (var s in _subscribers) s.Channel.Writer.TryComplete();
            }
            pool.ReleaseEntry(this);
            StopSource();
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
                    if (_stopped) break; // stopped on purpose meanwhile: its "no picture" is not a pause
                    var closed = source.SourceClosed;
                    var locked = source.ScreenLocked;
                    var ev = new SourceEvent(frame, closed, locked);
                    Broadcast(ev);
                    if (closed) break;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* the capture or encoder failed: the viewers are told below */ }
            finally { EndForAll(); }
        }

        private void Broadcast(SourceEvent ev)
        {
            var needKey = false;
            lock (_subGate)
            {
                foreach (var s in _subscribers)
                    needKey |= s.Push(ev);
            }
            // One viewer fell behind and has caught up. A keyframe goes to everyone, so not more than two a second.
            var now = Environment.TickCount64;
            if (!needKey || now - _keyAskedMs < 500) return;
            _keyAskedMs = now;
            RequestKeyframe();
        }
    }
}
