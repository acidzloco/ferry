using Ferry.Screen.Host;

namespace Ferry.Screen.Windows.Capture;

public sealed record CapturedFrame(ReadOnlyMemory<byte> Bgra, int Width, int Height);

/// <summary>
/// Keeps a picture of the screen of a fixed size (chosen at start). When capture is lost it disposes the duplication
/// and recreates it every second (every 5 s after 5 failures); while lost, <see cref="Next"/> returns null and
/// <see cref="Unavailable"/> fires once. A new layout (resolution change) is fitted and centred in the same picture.
/// </summary>
public sealed class DesktopDuplicationCapture : IFrameProvider
{
    public delegate IDuplicationSet SetFactory(ScreenScope scope, int maxWidth, int maxHeight);

    private readonly ScreenScope _scope;
    private readonly SetFactory _factory;
    private readonly TimeProvider _time;
    private readonly byte[] _clean, _out;
    private readonly PointerState _pointer = new();
    private IDuplicationSet? _set;
    private int _offX, _offY, _failures;
    private DateTimeOffset _retryAt;

    public DesktopDuplicationCapture(ScreenScope scope, int maxLongEdge = 1920)
        : this(scope, maxLongEdge, (s, w, h) => new DxgiDuplicationSet(s, w, h), null) { }

    internal DesktopDuplicationCapture(ScreenScope scope, int maxLongEdge, SetFactory factory, TimeProvider? time)
    {
        _scope = scope;
        _factory = factory;
        _time = time ?? TimeProvider.System;
        _set = factory(scope, maxLongEdge, maxLongEdge); // throws if no monitor can be found at all
        Width = _set.Layout.Width;
        Height = _set.Layout.Height;
        _clean = new byte[Width * Height * 4];
        _out = new byte[_clean.Length];
    }

    public int Width { get; }
    public int Height { get; }
    public bool Available { get; private set; } = true;

    /// <summary>Raised once each time capture becomes unavailable, with a short reason.</summary>
    public event Action<string>? Unavailable;

    /// <summary>The current picture (the last one when the screen hasn't changed), or null while unavailable.</summary>
    public CapturedFrame? Next(TimeSpan timeout)
    {
        if (_set == null)
        {
            if (_time.GetUtcNow() < _retryAt) return null;
            try
            {
                _set = _factory(_scope, Width, Height);
                _offX = ((Width - _set.Layout.Width) / 2) & ~1;
                _offY = ((Height - _set.Layout.Height) / 2) & ~1;
                Array.Clear(_clean);
            }
            catch (Exception e)
            {
                _set = null;
                Lose(e.Message);
                return null;
            }
        }

        try
        {
            _set.Acquire(_clean, Width, Height, Width * 4, _offX, _offY, (int)timeout.TotalMilliseconds, _pointer);
        }
        catch (CaptureLostException e)
        {
            Lose(e.Message);
            return null;
        }

        _failures = 0;
        Available = true;
        _clean.CopyTo(_out, 0);
        if (_pointer is { Visible: true, Shape: { } shape })
            CursorBlender.Blend(_out, Width, Height, Width * 4, _pointer.X, _pointer.Y, shape, _pointer.Scale);
        return new CapturedFrame(_out, Width, Height);
    }

    /// <summary>Drops the current duplication (also used when the display layout is known to have changed).</summary>
    public void Lose(string reason)
    {
        _set?.Dispose();
        _set = null;
        _failures++;
        _retryAt = _time.GetUtcNow() + (_failures > 5 ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(1));
        if (!Available) return;
        Available = false;
        Unavailable?.Invoke(reason);
    }

    public void Dispose()
    {
        _set?.Dispose();
        _set = null;
    }
}
