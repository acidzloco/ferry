using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Windows.Capture;

namespace Ferry.Screen.Windows.Codec;

/// <summary>
/// The host's screen as H.264: capture → NV12 → encoder, one frame per <see cref="NextAsync"/> call, paced at the
/// target fps (pull model, so no frame is ever dropped inside the source — the server's flow control decides).
/// Nothing is captured before <see cref="Start"/>; <see cref="Stop"/> releases capture and encoder.
/// </summary>
public sealed class WindowsScreenSource : IScreenSource
{
    private int _fps;
    /// <summary>Pictures a second when the graphics card has no encoder left: the processor does the work then, and at full
    /// speed it slowed the PC's own programs down.</summary>
    internal const int OverflowFps = 20;
    private readonly Func<ScreenScope, IFrameProvider> _providerFactory;
    private readonly EncoderChoice _choice;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stopped = new();
    private IFrameProvider? _frames;
    private MfH264Encoder? _encoder;
    private byte[] _nv12 = [];
    private DateTimeOffset _due, _started;
    private volatile bool _keyRequested;
    private int? _pendingBitrate;
    private readonly Func<bool> _userDesktopShowing;

    public WindowsScreenSource(int fps = 30, int maxLongEdge = 1920, EncoderChoice choice = EncoderChoice.Auto)
        : this(fps, scope => scope.Kind == CaptureSourceKind.Window
            ? new WindowCapture(scope, maxLongEdge)
            : new DesktopDuplicationCapture(scope, maxLongEdge), choice, null) { }

    internal WindowsScreenSource(int fps, Func<ScreenScope, IFrameProvider> providerFactory, EncoderChoice choice = EncoderChoice.Auto,
        TimeProvider? time = null, Func<bool>? userDesktopShowing = null)
    {
        _userDesktopShowing = userDesktopShowing ?? new SecureScreenCheck().UserDesktopShowing;
        _fps = fps;
        _providerFactory = providerFactory;
        _choice = choice;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Which encoder is in use (after Start).</summary>
    public string EncoderDescription => _encoder?.Description ?? "";

    /// <summary>Raised when the screen can't be captured for a while (locked, UAC, display change).</summary>
    public event Action<string>? Unavailable;

    public VideoConfig Start(ScreenScope scope, int maxBitrate)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopped.IsCancellationRequested, this);
            _frames = _providerFactory(scope);
            _frames.Unavailable += r => Unavailable?.Invoke(r);
            try
            {
                _encoder = new MfH264Encoder(_frames.Width, _frames.Height, _fps, maxBitrate, _choice);
            }
            catch
            {
                _frames.Dispose();
                _frames = null;
                throw;
            }
            if (!_encoder.IsHardware && _choice == EncoderChoice.Auto && MfH264Encoder.HardwareAvailable) _fps = Math.Min(_fps, OverflowFps);
            _nv12 = new byte[Nv12.Size(_frames.Width, _frames.Height)];
            if (!_fineTimer) _fineTimer = timeBeginPeriod(1) == 0; // Windows waits in steps of 15.6 ms otherwise: too coarse for 60 fps
            _started = _due = _time.GetUtcNow();
            return new VideoConfig("h264", _frames.Width, _frames.Height, _fps, maxBitrate);
        }
    }

    public async ValueTask<EncodedFrame?> NextAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopped.Token);
        var interval = TimeSpan.FromSeconds(1.0 / _fps);
        var now = _time.GetUtcNow();
        if (_due > now) await Task.Delay(_due - now, _time, linked.Token).ConfigureAwait(false);
        now = _time.GetUtcNow();
        _due = _due + interval < now ? now + interval : _due + interval; // fell behind: don't burst to catch up
        ct.ThrowIfCancellationRequested();
        return await Task.Run(CaptureAndEncode, linked.Token).ConfigureAwait(false);
    }

    private EncodedFrame? CaptureAndEncode()
    {
        lock (_gate)
        {
            if (_frames == null || _encoder == null) return null;
            var picture = _frames.Next(TimeSpan.Zero);
            if (picture == null) return null;
            Nv12.FromBgra(picture.Bgra.Span, picture.Width, picture.Height, picture.Width * 4, _nv12);
            if (_keyRequested) { _keyRequested = false; _encoder.ForceKeyframe(); }
            if (_pendingBitrate is { } rate) { _pendingBitrate = null; _encoder.SetBitrate(rate); }
            return _encoder.Encode(_nv12, (long)(_time.GetUtcNow() - _started).TotalMilliseconds);
        }
    }

    public void RequestKeyframe() => _keyRequested = true;

    /// <summary>Locked, UAC or sign-in screen: the same check the capture uses before showing anything.</summary>
    public bool ScreenLocked => !_userDesktopShowing();

    /// <summary>True when a captured desktop app window closed on the host.</summary>
    public bool SourceClosed => _frames?.IsClosed == true;

    public void SetBitrate(int bps) => _pendingBitrate = bps;

    private bool _fineTimer;
    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    public void Stop()
    {
        _stopped.Cancel();
        lock (_gate)
        {
            if (_fineTimer) { _fineTimer = false; timeEndPeriod(1); }
            _encoder?.Dispose();
            _encoder = null;
            _frames?.Dispose();
            _frames = null;
        }
    }
}
