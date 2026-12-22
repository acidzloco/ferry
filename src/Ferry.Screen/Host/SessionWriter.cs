using Ferry.Screen.Protocol;

namespace Ferry.Screen.Host;

/// <summary>
/// The only thing that writes to a session's stream. Two lanes: control/video (FIFO, each send completes when written)
/// and audio (bounded, oldest packet dropped when full). Before every control/video message the audio lane is drained,
/// so sound never waits behind queued video. A message already being written is never interrupted.
/// </summary>
internal sealed class SessionWriter : IAsyncDisposable
{
    /// <summary>25 × 20 ms = 500 ms of sound.</summary>
    public const int AudioLaneCapacity = 25;

    /// <summary>How long <see cref="DisposeAsync"/> waits for a write in progress before closing the connection.</summary>
    public static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(2);

    private readonly Stream _stream;
    private readonly Action? _abort;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Queue<(ScreenMessage Message, TaskCompletionSource Done)> _main = new();
    private readonly LinkedList<ScreenMessage> _audio = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;
    private Exception? _failed;
    private bool _completing;
    private int _dropped;

    /// <param name="abort">Closes the connection: used when a write is stuck (viewer gone, send buffer full).</param>
    public SessionWriter(Stream stream, Action? abort = null, TimeProvider? time = null)
    {
        _stream = stream;
        _abort = abort;
        _time = time ?? TimeProvider.System;
        _pump = Task.Run(PumpAsync);
    }

    public int DroppedAudio => Volatile.Read(ref _dropped);

    /// <summary>Control/video lane. Completes when written; faults with the write error if the stream broke.</summary>
    public Task SendAsync(ScreenMessage m)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_failed != null) { done.SetException(_failed); return done.Task; }
            if (_completing) { done.SetException(new ObjectDisposedException(nameof(SessionWriter))); return done.Task; }
            _main.Enqueue((m, done));
        }
        _signal.Release();
        return done.Task;
    }

    /// <summary>Audio lane: <see cref="AudioState"/> or <see cref="Audio"/>. Never blocks; drops the oldest Audio when full.</summary>
    public void QueueAudio(ScreenMessage m)
    {
        if (m is not (Audio or AudioState)) throw new ArgumentException("Audio lane takes AudioState or Audio.", nameof(m));
        lock (_gate)
        {
            if (_failed != null || _completing) return;
            _audio.AddLast(m);
            while (_audio.Count > AudioLaneCapacity)
            {
                var oldest = _audio.First;
                while (oldest != null && oldest.Value is not Audio) oldest = oldest.Next;
                if (oldest == null) break; // only states left: keep them all
                _audio.Remove(oldest);
                _dropped++;
            }
        }
        _signal.Release();
    }

    /// <summary>Drops the queued Audio packets (the states stay): sound that must stop now is never flushed later.</summary>
    public void DropAudio()
    {
        lock (_gate)
        {
            for (var node = _audio.First; node != null;)
            {
                var next = node.Next;
                if (node.Value is Audio) { _audio.Remove(node); _dropped++; }
                node = next;
            }
        }
    }

    /// <summary>Writes what is queued (within <paramref name="timeout"/>), then stops taking messages.</summary>
    public async Task CompleteAsync(TimeSpan timeout)
    {
        lock (_gate) _completing = true;
        _signal.Release();
        try { await _pump.WaitAsync(timeout); }
        catch (TimeoutException) { }
        catch (Exception) { /* a failed write already failed the senders */ }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (true)
            {
                await _signal.WaitAsync(_stop.Token);
                while (true)
                {
                    ScreenMessage? audio = null;
                    (ScreenMessage Message, TaskCompletionSource Done)? main = null;
                    lock (_gate)
                    {
                        if (_audio.First is { } first) { audio = first.Value; _audio.RemoveFirst(); }
                        else if (_main.Count > 0) main = _main.Dequeue();
                        else if (_completing) return;
                    }
                    if (audio != null) { await ScreenCodec.WriteAsync(_stream, audio, CancellationToken.None); continue; }
                    if (main is not { } m) break;
                    try { await ScreenCodec.WriteAsync(_stream, m.Message, CancellationToken.None); }
                    catch (Exception e) { m.Done.TrySetException(e); throw; }
                    m.Done.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { Fail(new ObjectDisposedException(nameof(SessionWriter))); }
        catch (Exception e) { Fail(e); }
    }

    private void Fail(Exception e)
    {
        List<TaskCompletionSource> pending;
        lock (_gate)
        {
            _failed ??= e;
            pending = _main.Select(x => x.Done).ToList();
            _main.Clear();
            _audio.Clear();
        }
        foreach (var p in pending) p.TrySetException(_failed);
    }

    /// <summary>Stops the pump. A write that doesn't finish within <see cref="DisposeTimeout"/> is ended by closing
    /// the connection, so cleanup never hangs on a viewer that has gone away.</summary>
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await _pump.WaitAsync(DisposeTimeout, _time); }
        catch (TimeoutException)
        {
            try { _abort?.Invoke(); } catch { /* already closed */ }
            try { await _pump.WaitAsync(DisposeTimeout, _time); } catch { /* given up: the socket is closed */ }
        }
        catch { /* the pump's own failure was already reported */ }
        _stop.Dispose();
        _signal.Dispose();
    }
}
