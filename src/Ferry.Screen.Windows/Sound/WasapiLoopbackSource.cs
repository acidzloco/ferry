using System.Runtime.InteropServices;
using System.Threading.Channels;
using Ferry.Screen.Host;
using Ferry.Screen.Sound;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Ferry.Screen.Windows.Sound;

/// <param name="Bits">Bits per sample (32 float, or 16/24/32 integer PCM).</param>
public sealed record LoopbackFormat(int SampleRate, int Channels, bool IsFloat, int Bits)
{
    /// <summary>What the channels are (dwChannelMask); 0 = not told.</summary>
    public int ChannelMask { get; init; }
}

/// <summary>What the default output device plays, as raw buffers (seam for tests; real one is <see cref="NaudioLoopback"/>).</summary>
public interface ILoopbackCapture : IDisposable
{
    LoopbackFormat Format { get; }
    string DeviceName { get; }
    /// <summary>A buffer; the flag is WASAPI's "silent" marker.</summary>
    event Action<ReadOnlyMemory<byte>, bool>? Data;
    /// <summary>The capture ended by itself (device invalidated, format changed…); null = a normal stop.</summary>
    event Action<Exception?>? Stopped;
    void Start();
    /// <summary>Host software volume scalar in (0, 1], or 1 when hardware volume / muted / below 1 %.</summary>
    float SoftwareVolumeScalar => 1f;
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
    private readonly Action<Action> _post;
    /// <summary>Guards the capture state; OnData takes it on the capture thread, so a capture is never disposed
    /// (which joins that thread) while holding it.</summary>
    private readonly object _gate = new();
    /// <summary>One open/stop at a time (device changes come from the thread pool).</summary>
    private readonly object _openGate = new();
    private const int MaxReopens = 3;
    private int _reopens;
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
    private volatile bool _fullLevel;

    public bool FullLevel { get => _fullLevel; set => _fullLevel = value; }

    public WasapiLoopbackSource() : this(() => NaudioLoopback.Open(), new NaudioEndpointNotifier(), TimeProvider.System) { }

    /// <param name="post">Runs a reopen off the capture thread (default: the thread pool).</param>
    public WasapiLoopbackSource(Func<ILoopbackCapture?> open, IEndpointNotifier notifier, TimeProvider? time = null,
        Action<Action>? post = null)
    {
        _open = open;
        _notifier = notifier;
        _time = time ?? TimeProvider.System;
        _post = post ?? (a => ThreadPool.QueueUserWorkItem(_ => a()));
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

    /// <summary>Opens loopback on the current default output device, replacing any capture. Never throws: a failure
    /// raises <see cref="Unavailable"/> (the picture is unaffected).</summary>
    private void Open(bool announce)
    {
        string? failure = null;
        string? opened = null;
        lock (_openGate)
        {
            ILoopbackCapture? capture;
            try { capture = _open(); }
            catch (Exception) { capture = null; }
            ILoopbackCapture? old;
            lock (_gate)
            {
                if (_stopped) { old = capture; capture = null; }
                else
                {
                    old = _capture;
                    _capture = capture;
                    _converter = capture == null ? null : new PcmConverter(capture.Format.SampleRate, capture.Format.Channels, capture.Format.ChannelMask);
                }
            }
            DisposeQuietly(old); // outside _gate: its capture thread may be waiting for it
            if (_stopped) return;
            if (capture == null) failure = "no output device";
            else
            {
                capture.Data += (data, silent) => OnData(capture, data.Span, silent);
                capture.Stopped += e => OnStopped(capture, e);
                try
                {
                    capture.Start();
                    opened = capture.DeviceName;
                }
                catch (Exception)
                {
                    lock (_gate)
                        if (_capture == capture) (_capture, _converter) = (null, null);
                    DisposeQuietly(capture);
                    failure = "sound device could not start";
                }
            }
        }
        if (failure != null) Unavailable?.Invoke(failure);
        else if (announce && opened != null) DeviceChanged?.Invoke(opened);
    }

    private void OnDefaultChanged() => Open(announce: true);

    /// <summary>Windows ended the capture (device invalidated, format changed, driver reset): open the default device
    /// again, a few times per session at most. Runs off the capture thread, which may be the one calling.</summary>
    private void OnStopped(ILoopbackCapture from, Exception? error)
    {
        if (error == null) return;
        lock (_gate)
            if (_stopped || from != _capture) return; // stale or ours
        if (Interlocked.Increment(ref _reopens) > MaxReopens)
        {
            Unavailable?.Invoke("sound device keeps failing");
            return;
        }
        _post(() => Open(announce: false));
    }

    private static void DisposeQuietly(IDisposable? d)
    {
        try { d?.Dispose(); }
        catch (Exception) { /* the device may be gone */ }
    }

    private void OnData(ILoopbackCapture from, ReadOnlySpan<byte> data, bool silentFlag)
    {
        lock (_gate)
        {
            if (_stopped || from != _capture || _converter == null) return;
            _callbacks++;
            // A buffer flagged Silent still stands for its length of time: feed it as zeros so frames keep their 20 ms
            // (some PCs deliver 5 ms buffers with every other one flagged while a video plays). Silence is skipped per
            // whole frame below, never by throwing away part of one.
            ReadOnlySpan<float> samples;
            if (silentFlag)
            {
                var count = data.Length / (from.Format.Bits / 8);
                if (_floats.Length < count) _floats = new float[count];
                Array.Clear(_floats, 0, count);
                samples = _floats.AsSpan(0, count);
            }
            else samples = ToFloats(from.Format, data);
            if (_fullLevel)
            {
                var scalar = from.SoftwareVolumeScalar;
                if (scalar is >= 0.01f and < 0.999f) samples = ApplyInverseVolume(samples, scalar);
            }
            var peak = 0f;
            foreach (var v in samples) peak = Math.Max(peak, Math.Abs(v));
            if (peak == 0f) _silent++;
            _peak = Math.Max(_peak, peak);
            _converter.Push(samples);
            var now = (long)_time.GetElapsedTime(_started).TotalMilliseconds;
            while (_converter.TryTakeFrame(_frame))
            {
                if (!_frame.AsSpan().ContainsAnyExcept((short)0)) continue; // a silent 20 ms frame: nothing is sent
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

    private ReadOnlySpan<float> ApplyInverseVolume(ReadOnlySpan<float> samples, float scalar)
    {
        if (_floats.Length < samples.Length) _floats = new float[samples.Length];
        var inv = 1f / scalar;
        for (var i = 0; i < samples.Length; i++)
            _floats[i] = samples[i] * inv; // the converter turns down what is too loud
        return _floats.AsSpan(0, samples.Length);
    }

    public ValueTask<EncodedAudio> NextAsync(CancellationToken ct) => _packets.Reader.ReadAsync(ct);

    public void Stop()
    {
        _notifier.DefaultRenderChanged -= OnDefaultChanged;
        lock (_openGate)
        {
            ILoopbackCapture? old;
            lock (_gate)
            {
                _stopped = true;
                (old, _capture) = (_capture, null);
            }
            DisposeQuietly(old); // outside _gate (joins the capture thread)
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
    private readonly MMDevice? _device;

    private NaudioLoopback(WasapiRecorder recorder, MMDevice? device, string name)
    {
        _recorder = recorder;
        _device = device;
        DeviceName = name;
        var w = recorder.WaveFormat;
        Format = new LoopbackFormat(w.SampleRate, w.Channels, w.Encoding == WaveFormatEncoding.IeeeFloat
            || (w is WaveFormatExtensible x && x.SubFormat == IeeeFloat), w.BitsPerSample)
            { ChannelMask = w is WaveFormatExtensible e ? (int)e.ChannelMask : 0 };
        _recorder.DataAvailable += (data, flags, _, _) => Data?.Invoke(data.ToArray(), (flags & AudioClientBufferFlags.Silent) != 0);
        _recorder.RecordingStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }

    public LoopbackFormat Format { get; }
    public string DeviceName { get; }
    public event Action<ReadOnlyMemory<byte>, bool>? Data;
    public event Action<Exception?>? Stopped;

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
        return new NaudioLoopback(recorder, device, device.FriendlyName);
    }

    public float SoftwareVolumeScalar
    {
        get
        {
            if (_device == null) return 1f;
            try
            {
                var ep = _device.AudioEndpointVolume;
                // ENDPOINT_HARDWARE_SUPPORT_VOLUME = 0x1: loopback taps before hardware volume, so don't divide.
                if (((int)ep.HardwareSupport & 1) != 0 || ep.Mute) return 1f;
                var scalar = ep.MasterVolumeLevelScalar;
                return scalar < 0.01f ? 1f : scalar;
            }
            catch (Exception) { return 1f; }
        }
    }

    public void Start() => _recorder.StartRecording();

    public void Dispose()
    {
        try { _recorder.StopRecording(); } catch { /* device may be gone */ }
        _recorder.Dispose();
        _device?.Dispose();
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
