using System.Threading.Channels;
using Android.Content;
using Android.Hardware.Display;
using Android.Media;
using Android.Views;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using MediaProjection = Android.Media.Projection.MediaProjection;

namespace Ferry.Android.Platform;

/// <summary>
/// One MediaProjection consent (the "Start recording or casting" prompt): makes a fresh screen source per viewer session.
/// The projection itself ends when the phone stops sharing (<see cref="Dispose"/>).
/// </summary>
public sealed class AndroidScreenCapture : IDisposable
{
    private readonly Context _context;
    private readonly MediaProjection _projection;
    private readonly ProjectionCallback _callback;
    private readonly Lock _gate = new();
    private VirtualDisplay? _display;
    private AndroidScreenSource? _current;

    public AndroidScreenCapture(Context context, MediaProjection projection, Action? onStopped = null)
    {
        _context = context;
        _projection = projection;
        _callback = new ProjectionCallback(onStopped);
        // Android 14+: the projection refuses createVirtualDisplay without a registered callback.
        try { projection.RegisterCallback(_callback, new global::Android.OS.Handler(global::Android.OS.Looper.MainLooper!)); }
        catch (Java.Lang.IllegalStateException) { }
    }

    /// <summary>The display's size when the running capture started; null while nothing is captured.</summary>
    public (int Width, int Height)? CapturedSize { get { lock (_gate) return _current?.StartedSize; } }

    private sealed class ProjectionCallback(Action? onStopped) : MediaProjection.Callback
    {
        public override void OnStop() => onStopped?.Invoke(); // the system ended capture (rotation on some phones, lock, user stop)
    }

    /// <summary>Sound for a viewer session: AudioPlaybackCapture on the same projection (see AndroidAudioSource).</summary>
    public Ferry.Screen.Host.IAudioSource CreateAudioSource(Action<string>? log = null) => new AndroidAudioSource(_context, _projection, log);

    public IScreenSource CreateSource()
    {
        lock (_gate)
        {
            global::Android.Util.Log.Info("FerryScreen", $"CreateSource (hadCurrent={_current != null}, hasDisplay={_display != null})");
            _current?.Stop();
            _current = new AndroidScreenSource(_context, AttachDisplay, DetachDisplay);
            return _current;
        }
    }

    /// <summary>
    /// Creates the single VirtualDisplay on first use, and on later starts (rotation, next viewer) resizes it and swaps
    /// the surface instead of calling CreateVirtualDisplay again (Android 14+/17 rejects reusing a MediaProjection
    /// token for a second VirtualDisplay).
    /// </summary>
    private void AttachDisplay(int width, int height, int density, global::Android.Views.Surface input)
    {
        lock (_gate)
        {
            if (_display == null)
            {
                global::Android.Util.Log.Info("FerryScreen", $"AttachDisplay: CreateVirtualDisplay {width}x{height} dpi={density}");
                _display = _projection.CreateVirtualDisplay("Ferry", width, height, density,
                    (DisplayFlags)16 /* AUTO_MIRROR */, input, null, null);
            }
            else
            {
                global::Android.Util.Log.Info("FerryScreen", $"AttachDisplay: Resize+SetSurface {width}x{height} dpi={density}");
                _display.Resize(width, height, density);
                _display.Surface = input;
            }
        }
    }

    private void DetachDisplay()
    {
        lock (_gate)
        {
            if (_display == null) return;
            global::Android.Util.Log.Info("FerryScreen", "DetachDisplay: Surface=null");
            try { _display.Surface = null; } catch (Java.Lang.IllegalStateException) { }
        }
    }

    public void Dispose()
    {
        VirtualDisplay? display;
        lock (_gate)
        {
            _current?.Stop();
            _current = null;
            display = _display;
            _display = null;
        }
        try { display?.Release(); } catch (Java.Lang.IllegalStateException) { }
        try { _projection.Stop(); } catch (Java.Lang.IllegalStateException) { }
        try { _projection.UnregisterCallback(_callback); } catch (Java.Lang.IllegalStateException) { }
    }
}

/// <summary>
/// Phone screen → H.264 by the hardware encoder: a VirtualDisplay mirrors the screen onto the MediaCodec input surface;
/// the encoder's output frames go out as <see cref="EncodedFrame"/> (pts in ms from the first frame, key flag kept).
/// </summary>
public sealed class AndroidScreenSource : IScreenSource
{
    public const int Fps = 30;
    private const int ColorFormatSurface = 0x7F000789; // MediaFormat COLOR_FormatSurface
    private const string Mime = "video/avc";

    private readonly Context _context;
    private readonly Action<int, int, int, global::Android.Views.Surface> _attachDisplay;
    private readonly Action _detachDisplay;
    private readonly Channel<EncodedFrame> _frames = Channel.CreateBounded<EncodedFrame>(new BoundedChannelOptions(32)
    {
        SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly Lock _gate = new();
    private MediaCodec? _codec;
    private global::Android.Views.Surface? _inputSurface;
    private CancellationTokenSource? _loop;
    private long _baseUs = -1;
    private byte[]? _config;
    private int _width, _height, _bitrate;
    private bool _stopped;

    public AndroidScreenSource(Context context, Action<int, int, int, global::Android.Views.Surface> attachDisplay, Action detachDisplay)
    {
        _context = context;
        _attachDisplay = attachDisplay;
        _detachDisplay = detachDisplay;
    }

    private (int Width, int Height) _started;

    /// <summary>The display's size when this capture started; null before that and after it stopped.</summary>
    internal (int Width, int Height)? StartedSize { get { lock (_gate) return _codec == null ? null : _started; } }

    /// <summary>The display's size as it is held now.</summary>
    internal static (int Width, int Height) DisplaySize(Context context)
    {
        var size = new global::Android.Graphics.Point();
        var display = (context.GetSystemService(Context.DisplayService) as global::Android.Hardware.Display.DisplayManager)
            ?.GetDisplay(global::Android.Views.Display.DefaultDisplay);
#pragma warning disable CA1422 // GetRealSize: still honoured; follows the current rotation on older and newer builds
        display?.GetRealSize(size);
#pragma warning restore CA1422
        if (size.X > 0 && size.Y > 0) return (size.X, size.Y);
        var dm = context.Resources!.DisplayMetrics!;
        return (dm.WidthPixels, dm.HeightPixels);
    }

    public VideoConfig Start(ScreenScope scope, int maxBitrate)
    {
        // The real display size follows the rotation (an app-locked portrait activity's Resources stay portrait).
        var dm = _context.Resources!.DisplayMetrics!;
        var (w, h) = DisplaySize(_context);
        _started = (w, h);
        _width = Math.Max(16, w / 16 * 16);
        _height = Math.Max(16, h / 16 * 16);
        global::Android.Util.Log.Info("FerryScreen",
            $"Start: size={w}x{h} resDm={dm.WidthPixels}x{dm.HeightPixels} enc={_width}x{_height}");
        _bitrate = maxBitrate;
        var format = MediaFormat.CreateVideoFormat(Mime, _width, _height)!;
        format.SetInteger(MediaFormat.KeyColorFormat, ColorFormatSurface);
        format.SetInteger(MediaFormat.KeyBitRate, _bitrate);
        format.SetInteger(MediaFormat.KeyFrameRate, Fps);
        // Keyframes every 3 s (RequestKeyframe handles connect/restart): avoids wasting bits on 1 s IDRs at high res.
        format.SetInteger(MediaFormat.KeyIFrameInterval, 3);
        // Cap FPS before the encoder so we never drop an encoded P-frame (dropping P-frames breaks the reference chain).
        try { format.SetFloat("max-fps-to-encoder", Fps); } catch (Java.Lang.Exception) { }
        try { format.SetFloat("operating-rate", Fps); } catch (Java.Lang.Exception) { /* a hint only */ }
        var codec = MediaCodec.CreateEncoderByType(Mime)!;
        try
        {
            // High Profile (AVCProfileHigh = 8) sharpens fine UI text and charts; fall back to default profile if rejected.
            format.SetInteger(MediaFormat.KeyProfile, 8);
            codec.Configure(format, null, null, MediaCodecConfigFlags.Encode);
        }
        catch (Java.Lang.Exception)
        {
            codec.Release();
            codec = MediaCodec.CreateEncoderByType(Mime)!;
            var fallback = MediaFormat.CreateVideoFormat(Mime, _width, _height)!;
            fallback.SetInteger(MediaFormat.KeyColorFormat, ColorFormatSurface);
            fallback.SetInteger(MediaFormat.KeyBitRate, _bitrate);
            fallback.SetInteger(MediaFormat.KeyFrameRate, Fps);
            fallback.SetInteger(MediaFormat.KeyIFrameInterval, 3);
            try { fallback.SetFloat("max-fps-to-encoder", Fps); } catch (Java.Lang.Exception) { }
            try { fallback.SetFloat("operating-rate", Fps); } catch (Java.Lang.Exception) { }
            codec.Configure(fallback, null, null, MediaCodecConfigFlags.Encode);
        }
        var input = codec.CreateInputSurface()!;
        codec.Start();
        var density = (int)dm.DensityDpi;
        _attachDisplay(_width, _height, density, input);
        lock (_gate)
        {
            _codec = codec;
            _inputSurface = input;
            _loop = new CancellationTokenSource();
            _loop.Token.Register(() => { });
            _ = Task.Run(() => PumpAsync(codec, _loop.Token));
        }
        return new VideoConfig("h264", _width, _height, Fps, _bitrate);
    }

    private async Task PumpAsync(MediaCodec codec, CancellationToken ct)
    {
        var info = new MediaCodec.BufferInfo();
        while (!ct.IsCancellationRequested)
        {
            int index;
            try { index = codec.DequeueOutputBuffer(info, 10_000); }
            catch (Java.Lang.IllegalStateException) { break; }
            if (index >= 0)
            {
                byte[]? data = null;
                var flags = info.Flags;
                var ptsUs = info.PresentationTimeUs;
                try
                {
                    if (info.Size > 0 && codec.GetOutputBuffer(index) is { } bb)
                    {
                        data = new byte[info.Size];
                        bb.Position(info.Offset);
                        bb.Get(data, 0, info.Size);
                    }
                }
                finally
                {
                    try { codec.ReleaseOutputBuffer(index, false); } catch (Java.Lang.IllegalStateException) { /* codec gone */ }
                }
                if (data == null) continue;
                if ((flags & MediaCodecBufferFlags.CodecConfig) != 0)
                {
                    // SPS/PPS are not in-band on every encoder (prepend-sps-pps-to-idr-frames = 0 seen on Honor):
                    // keep them and put them in front of each key frame so the PC decoder can start.
                    _config = _config == null ? data : [.. _config, .. data];
                }
                else
                {
                    if (_baseUs < 0) _baseUs = ptsUs;
                    var ptsMs = Math.Max(0, (ptsUs - _baseUs) / 1000);
                    var key = (flags & MediaCodecBufferFlags.KeyFrame) != 0;
                    // Never drop encoded P-frames: every output frame is sent in order (Wait backpressures the encoder
                    // input surface cleanly if the link slows down, avoiding broken reference frames / macroblocking).
                    var payload = key && _config != null ? [.. _config, .. data] : data;
                    try { await _frames.Writer.WriteAsync(new EncodedFrame(ptsMs, key, payload), ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    catch (ChannelClosedException) { break; }
                }
            }
            else if (index == (int)MediaCodecInfoState.TryAgainLater)
            {
                await Task.Delay(1, ct).ConfigureAwait(false);
            }
        }
    }

    public ValueTask<EncodedFrame?> NextAsync(CancellationToken ct) => ReadAsync(ct);

    private async ValueTask<EncodedFrame?> ReadAsync(CancellationToken ct)
    {
        try
        {
            if (!await _frames.Reader.WaitToReadAsync(ct).ConfigureAwait(false)) return null;
            return _frames.Reader.TryRead(out var f) ? f : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public void RequestKeyframe()
    {
        MediaCodec? codec;
        lock (_gate) codec = _codec;
        if (codec == null) return;
        try
        {
            var b = new global::Android.OS.Bundle();
            b.PutInt("request-sync", 1);
            codec.SetParameters(b);
        }
        catch (Java.Lang.IllegalStateException) { }
    }

    public void SetBitrate(int bps)
    {
        MediaCodec? codec;
        lock (_gate) codec = _codec;
        if (codec == null) return;
        try
        {
            var b = new global::Android.OS.Bundle();
            b.PutInt("video-bitrate", bps);
            codec.SetParameters(b);
        }
        catch (Java.Lang.IllegalStateException) { }
    }

    public void Stop()
    {
        MediaCodec? codec;
        global::Android.Views.Surface? input;
        CancellationTokenSource? loop;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            codec = _codec;
            input = _inputSurface;
            loop = _loop;
            _codec = null;
            _inputSurface = null;
            _loop = null;
        }
        _frames.Writer.TryComplete();
        try { loop?.Cancel(); } catch (ObjectDisposedException) { }
        _detachDisplay();
        try
        {
            codec?.Stop();
            codec?.Release();
        }
        catch (Java.Lang.IllegalStateException) { }
        try { input?.Release(); } catch (Java.Lang.IllegalStateException) { }
        loop?.Dispose();
    }
}
