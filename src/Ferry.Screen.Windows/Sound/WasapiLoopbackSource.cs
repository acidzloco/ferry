using System.Runtime.InteropServices;
using System.Threading.Channels;
using Ferry.Screen.Host;
using Ferry.Screen.Sound;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Ferry.Screen.Windows.Sound;

/// <param name="Bits">Bits per sample (32 float, or 16/24/32 integer PCM).</param>
public sealed record LoopbackFormat(int SampleRate, int Channels, bool IsFloat, int Bits);

/// <summary>What the default output device plays, as raw buffers (seam for tests; real one is <see cref="NaudioLoopback"/>).</summary>
public interface ILoopbackCapture : IDisposable
{
    LoopbackFormat Format { get; }
    string DeviceName { get; }
    /// <summary>A buffer; the flag is WASAPI's "silent" marker.</summary>
    event Action<ReadOnlyMemory<byte>, bool>? Data;
    void Start();
}

/// <summary>Tells when the default output (render) device changes.</summary>
public interface IEndpointNotifier : IDisposable
{
    event Action? DefaultRenderChanged;
}

/// <summary>Counters for the owner's probe (ScreenHarness --sound). Levels and counts only, never samples.</summary>
public sealed record LoopbackStats(long Callbacks, long SilentBuffers, long Packets, double PeakDbfs, double EncodeMsMean);

/// <summary>
/// <see cref="IAudioSource"/> on Windows: WASAPI loopback of the default output device (never a microphone) →
/// <see cref="PcmConverter"/> → Opus. Silence (no callbacks, zero-filled or flagged-silent buffers) sends nothing.
/// When the default output device changes, capture moves to the new one; pts keep counting from <see cref="Start"/>.
/// </summary>
public sealed class WasapiLoopbackSource : IAudioSource
{
    private readonly Func<ILoopbackCapture?> _open;
    private readonly IEndpointNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Channel<EncodedAudio> _packets = Channel.CreateBounded<EncodedAudio>(new BoundedChannelOptions(50) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly OpusFrameEncoder _encoder = new();
    private readonly short[] _frame = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
    private readonly byte[] _packet = new byte[AudioFormat.MaxPacket];
    private ILoopbackCapture? _capture;
    private PcmConverter? _converter;
    private float[] _floats = [];
    private long _started;
    private bool _stopped;
    private long _callbacks, _silent, _sent;
    private double _peak, _encodeMs;

    public WasapiLoopbackSource() : this(() => NaudioLoopback.Open(), new NaudioEndpointNotifier(), TimeProvider.System) { }

    public WasapiLoopbackSource(Func<ILoopbackCapture?> open, IEndpointNotifier notifier, TimeProvider? time = null)
    {
        _open = open;
        _notifier = notifier;
        _time = time ?? TimeProvider.System;
    }

    public event Action<string>? DeviceChanged;
    public event Action<string>? Unavailable;

    public LoopbackStats Stats
    {
        get
        {
            lock (_gate)
                return new(_callbacks, _silent, _sent, _peak > 0 ? 20 * Math.Log10(_peak) : double.NegativeInfinity,
                    _sent == 0 ? 0 : _encodeMs / _sent);
        }
    }

    public void Start()
    {
        _started = _time.GetTimestamp();
        _notifier.DefaultRenderChanged += OnDefaultChanged;
        Open(announce: false);
    }

    private void Open(bool announce)
    {
        ILoopbackCapture? capture;
        try { capture = _open(); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { capture = null; }
        lock (_gate)
        {
            if (_stopped) { capture?.Dispose(); return; }
            _capture?.Dispose();
            _capture = capture;
            _converter = capture == null ? null : new PcmConverter(capture.Format.SampleRate, capture.Format.Channels);
        }
        if (capture == null)
        {
            Unavailable?.Invoke("no output device");
            return;
        }
        capture.Data += (data, silent) => OnData(capture, data.Span, silent);
        capture.Start();
        if (announce) DeviceChanged?.Invoke(capture.DeviceName);
    }

    private void OnDefaultChanged() => Open(announce: true);

    private void OnData(ILoopbackCapture from, ReadOnlySpan<byte> data, bool silentFlag)
    {
        lock (_gate)
        {
            if (_stopped || from != _capture || _converter == null) return;
            _callbacks++;
            var samples = ToFloats(from.Format, data);
            var peak = 0f;
            foreach (var v in samples) peak = Math.Max(peak, Math.Abs(v));
            if (silentFlag || peak == 0f)
            {
                _silent++;
                _converter.Clear();
                return;
            }
            _peak = Math.Max(_peak, peak);
            _converter.Push(samples);
            var now = (long)_time.GetElapsedTime(_started).TotalMilliseconds;
            while (_converter.TryTakeFrame(_frame))
            {
                var t = _time.GetTimestamp();
                var n = _encoder.Encode(_frame, _packet);
                _encodeMs += _time.GetElapsedTime(t).TotalMilliseconds;
                // This frame ended just before what is still pending: its first sample is 20 ms (+ pending) earlier.
                var pts = Math.Max(0, now - AudioFormat.FrameMs - _converter.Pending * 1000L / AudioFormat.SampleRate);
                _packets.Writer.TryWrite(new EncodedAudio(pts, _packet.AsSpan(0, n).ToArray()));
                _sent++;
            }
        }
    }

    private ReadOnlySpan<float> ToFloats(LoopbackFormat f, ReadOnlySpan<byte> data)
    {
        if (f.IsFloat && f.Bits == 32) return MemoryMarshal.Cast<byte, float>(data);
        var bytes = f.Bits / 8;
        var count = data.Length / bytes;
        if (_floats.Length < count) _floats = new float[count];
        for (var i = 0; i < count; i++)
        {
            var s = data.Slice(i * bytes, bytes);
            _floats[i] = f.Bits switch
            {
                16 => BitConverter.ToInt16(s) / 32768f,
                24 => ((s[2] << 24) | (s[1] << 16) | (s[0] << 8)) / 2147483648f,
                32 => BitConverter.ToInt32(s) / 2147483648f,
                _ => 0f,
            };
        }
        return _floats.AsSpan(0, count);
    }

    public ValueTask<EncodedAudio> NextAsync(CancellationToken ct) => _packets.Reader.ReadAsync(ct);

    public void Stop()
    {
        _notifier.DefaultRenderChanged -= OnDefaultChanged;
        lock (_gate)
        {
            _stopped = true;
            _capture?.Dispose();
            _capture = null;
        }
        _notifier.Dispose();
        _packets.Writer.TryComplete();
    }
}

/// <summary>The real loopback: shared-mode WASAPI on the default render (output) endpoint.</summary>
public sealed class NaudioLoopback : ILoopbackCapture
{
    /// <summary>KSDATAFORMAT_SUBTYPE_IEEE_FLOAT.</summary>
    private static readonly Guid IeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private readonly WasapiRecorder _recorder;

    private NaudioLoopback(WasapiRecorder recorder, string name)
    {
        _recorder = recorder;
        DeviceName = name;
        var w = recorder.WaveFormat;
        Format = new LoopbackFormat(w.SampleRate, w.Channels, w.Encoding == WaveFormatEncoding.IeeeFloat
            || (w is WaveFormatExtensible x && x.SubFormat == IeeeFloat), w.BitsPerSample);
        _recorder.DataAvailable += (data, flags, _, _) => Data?.Invoke(data.ToArray(), (flags & AudioClientBufferFlags.Silent) != 0);
    }

    public LoopbackFormat Format { get; }
    public string DeviceName { get; }
    public event Action<ReadOnlyMemory<byte>, bool>? Data;

    /// <summary>Opens loopback on the default output device, or null if there is none. <paramref name="pick"/> is the
    /// device lookup (tests check it is only ever asked for <see cref="DataFlow.Render"/>).</summary>
    public static ILoopbackCapture? Open(Func<DataFlow, Role, MMDevice?>? pick = null)
    {
        pick ??= (flow, role) =>
        {
            using var e = new MMDeviceEnumerator();
            return e.TryGetDefaultAudioEndpoint(flow, role, out var d) ? d : null;
        };
        var device = pick(DataFlow.Render, Role.Multimedia);
        if (device == null) return null;
        var recorder = new WasapiRecorderBuilder().WithDevice(device).WithLoopbackCapture().WithSharedMode().Build();
        return new NaudioLoopback(recorder, device.FriendlyName);
    }

    public void Start() => _recorder.StartRecording();

    public void Dispose()
    {
        try { _recorder.StopRecording(); } catch { /* device may be gone */ }
        _recorder.Dispose();
    }
}

/// <summary>Default output device changes, from Windows.</summary>
public sealed class NaudioEndpointNotifier : IEndpointNotifier
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _client;

    public NaudioEndpointNotifier()
    {
        _client = _enumerator.CreateNotificationClient(false);
        _client.DefaultDeviceChanged += (_, e) =>
        {
            if (e.Flow == DataFlow.Render && e.Role == Role.Multimedia) ThreadPool.QueueUserWorkItem(_ => DefaultRenderChanged?.Invoke());
        };
    }

    public event Action? DefaultRenderChanged;

    public void Dispose()
    {
        _client.Dispose();
        _enumerator.Dispose();
    }
}
