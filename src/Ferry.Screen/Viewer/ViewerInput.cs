using System.Diagnostics;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Viewer;

/// <summary>Where a point in the viewer's picture box lands on the host's picture, which is shown aspect-fit
/// (letterboxed) and centred. Results are 0..<see cref="ScreenProtocol.MaxCoordinate"/>.</summary>
public static class ViewportMap
{
    /// <summary>Null when the point is in the black bars (or there is no picture yet).</summary>
    public static (int X, int Y)? ToPicture(double px, double py, double boxW, double boxH, int picW, int picH)
    {
        if (!Fit(boxW, boxH, picW, picH, out var offX, out var offY, out var w, out var h)) return null;
        var nx = (px - offX) / w;
        var ny = (py - offY) / h;
        if (nx < 0 || nx > 1 || ny < 0 || ny > 1) return null;
        return (Scale(nx), Scale(ny));
    }

    /// <summary>For a drag that started inside the picture: points outside stick to the nearest edge.</summary>
    public static (int X, int Y) ToPictureClamped(double px, double py, double boxW, double boxH, int picW, int picH)
    {
        if (!Fit(boxW, boxH, picW, picH, out var offX, out var offY, out var w, out var h)) return (0, 0);
        return (Scale(Math.Clamp((px - offX) / w, 0, 1)), Scale(Math.Clamp((py - offY) / h, 0, 1)));
    }

    private static int Scale(double n) => (int)Math.Round(n * ScreenProtocol.MaxCoordinate);

    private static bool Fit(double boxW, double boxH, int picW, int picH, out double offX, out double offY, out double w, out double h)
    {
        offX = offY = w = h = 0;
        if (boxW <= 0 || boxH <= 0 || picW <= 0 || picH <= 0) return false;
        var scale = Math.Min(boxW / picW, boxH / picH);
        w = picW * scale;
        h = picH * scale;
        offX = (boxW - w) / 2;
        offY = (boxH - h) / 2;
        return true;
    }
}

/// <summary>
/// The viewer's outgoing input, before it hits the network: moves collapse into the latest and go at most every
/// <see cref="MoveIntervalMs"/>; other events go in order (a pending move first). At most <see cref="Limit"/> wait;
/// when full, events are dropped and a <see cref="ReleaseAll"/> goes out as soon as there is room, so nothing stays
/// held on the host. Thread-safe; time is passed in (ms).
/// </summary>
public sealed class ViewerInputQueue
{
    public const int Limit = 64;
    public const int MoveIntervalMs = 16;

    private readonly Lock _gate = new();
    private readonly Queue<ScreenMessage> _queue = new();
    private Pointer? _pendingMove;
    private long? _lastMoveMs;

    public bool ReleasePending { get { lock (_gate) return _releasePending; } }
    private bool _releasePending;

    public void Move(int x, int y)
    {
        lock (_gate) _pendingMove = new Pointer(PointerAction.Move, x, y, MouseButton.Left, 0);
    }

    /// <summary>A click, wheel or key. False when it was dropped (backlog full).</summary>
    public bool Post(ScreenMessage m)
    {
        lock (_gate)
        {
            if (_releasePending && _queue.Count < Limit)
            {
                _queue.Enqueue(new ReleaseAll());
                _releasePending = false;
            }
            if (_pendingMove is { } move && _queue.Count < Limit)
            {
                _queue.Enqueue(move);
                _pendingMove = null;
            }
            if (_queue.Count >= Limit)
            {
                _releasePending = true;
                return false;
            }
            _queue.Enqueue(m);
            return true;
        }
    }

    /// <summary>Focus lost / pointer left with keys held: forget what's waiting and tell the host to lift everything.</summary>
    public void ReleaseAll()
    {
        lock (_gate)
        {
            _queue.Clear();
            _pendingMove = null;
            _releasePending = false;
            _queue.Enqueue(new ReleaseAll());
        }
    }

    /// <summary>Control stopped: nothing more goes out.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _queue.Clear();
            _pendingMove = null;
            _releasePending = false;
        }
    }

    /// <summary>The next message to send now, or how long until a pending move is due (null: nothing waiting).</summary>
    public (ScreenMessage? Message, long? Wait) Next(long nowMs)
    {
        lock (_gate)
        {
            if (_queue.TryDequeue(out var m)) return (m, null);
            if (_releasePending)
            {
                _releasePending = false;
                return (new ReleaseAll(), null);
            }
            if (_pendingMove is not { } move) return (null, null);
            if (_lastMoveMs is { } last && nowMs - last < MoveIntervalMs) return (null, MoveIntervalMs - (nowMs - last));
            _pendingMove = null;
            _lastMoveMs = nowMs;
            return (move, null);
        }
    }
}

/// <summary>Sends a <see cref="ViewerInputQueue"/> on a background loop. A failed send ends the loop quietly (the
/// connection's reader reports the loss).</summary>
public sealed class ViewerInput : IAsyncDisposable
{
    private readonly ViewerInputQueue _queue = new();
    private readonly Func<ScreenMessage, CancellationToken, Task> _send;
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Task _loop;

    public ViewerInput(Func<ScreenMessage, CancellationToken, Task> send)
    {
        _send = send;
        _loop = Task.Run(RunAsync);
    }

    public void Move(int x, int y) { _queue.Move(x, y); Wake(); }
    public void Post(ScreenMessage m) { _queue.Post(m); Wake(); }
    public void ReleaseAll() { _queue.ReleaseAll(); Wake(); }
    public void Clear() => _queue.Clear();

    private void Wake()
    {
        if (_signal.CurrentCount == 0) _signal.Release();
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var (m, wait) = _queue.Next(_clock.ElapsedMilliseconds);
                if (m != null) { await _send(m, ct); continue; }
                if (wait is { } w) await _signal.WaitAsync(TimeSpan.FromMilliseconds(w), ct);
                else await _signal.WaitAsync(ct);
            }
        }
        catch (Exception) { /* stopped, or the connection is gone */ }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await _loop.WaitAsync(TimeSpan.FromSeconds(1)); } catch { /* closing anyway */ }
        _stop.Dispose();
    }
}
