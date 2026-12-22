using System.Diagnostics;
using System.Threading.Channels;
using Android.Content;
using Android.Media;
using Android.OS;
using Android.Media.Projection;
using Ferry.Screen.Host;
using Ferry.Screen.Sound;
using AndroidMediaFormat = Android.Media.AudioFormat;
using MediaProjection = Android.Media.Projection.MediaProjection;
using SoundFormat = Ferry.Screen.Sound.AudioFormat;

namespace Ferry.Android.Platform;

/// <summary>
/// <see cref="IAudioSource"/> on the phone: AudioPlaybackCapture (Android 10+) records what apps PLAY (media, games,
/// unknown) — never the microphone — onto the same MediaProjection as the screen, then the PCM is cut into 20 ms stereo
/// 48 kHz 16-bit frames, silent frames are skipped and the rest is Opus (the one wire format of Ferry's remote sound, no
/// wire change; the PC viewer plays it with the existing sound path). One source per time sound starts; <see cref="Stop"/>
/// releases the AudioRecord.
/// </summary>
public sealed class AndroidAudioSource : IAudioSource
{
    private readonly Context _context;
    private readonly MediaProjection _projection;
    private readonly Channel<EncodedAudio> _packets = Channel.CreateBounded<EncodedAudio>(
        new BoundedChannelOptions(50) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly OpusFrameEncoder _encoder = new();
    private readonly short[] _frame = new short[SoundFormat.FrameSamples * SoundFormat.Channels];
    private readonly byte[] _packet = new byte[SoundFormat.MaxPacket];
    private readonly Lock _gate = new();
    private AudioRecord? _record;
    private CancellationTokenSource? _loop;
    private Task? _pump;
    private long _started;
    private bool _stopped;

    public AndroidAudioSource(Context context, MediaProjection projection)
    {
        _context = context;
        _projection = projection;
    }

    public event Action<string>? DeviceChanged { add { } remove { } }
    public event Action<string>? Unavailable;

    /// <summary>The phone's own volume is not touched: the viewer's sound slider is the one that scales it.</summary>
    public bool FullLevel { get; set; }

    public void Start()
    {
        _started = Stopwatch.GetTimestamp();
        AudioRecord record;
        try
        {
            var configBuilder = new AudioPlaybackCaptureConfiguration.Builder(_projection)!;
            configBuilder.AddMatchingUsage(AudioUsageKind.Media);
            configBuilder.AddMatchingUsage(AudioUsageKind.Game);
            configBuilder.AddMatchingUsage(AudioUsageKind.Unknown);
            configBuilder.ExcludeUid(global::Android.OS.Process.MyUid()); // never loop our own sounds back
            var config = configBuilder.Build()!;
            var formatBuilder = new AndroidMediaFormat.Builder()!;
            formatBuilder.SetEncoding(global::Android.Media.Encoding.Pcm16bit);
            formatBuilder.SetSampleRate(SoundFormat.SampleRate);
            formatBuilder.SetChannelMask(ChannelOut.Stereo);
            var format = formatBuilder.Build()!;
            var buffer = SoundFormat.FrameSamples * SoundFormat.Channels * sizeof(short) * 4; // four 20 ms frames
            var builder = new AudioRecord.Builder();
            builder.SetAudioPlaybackCaptureConfig(config);
            builder.SetAudioFormat(format);
            builder.SetBufferSizeInBytes(buffer);
            record = builder.Build() ?? throw new InvalidOperationException("no audio record");
        }
        catch (Exception e)
        {
            throw new InvalidOperationException("audio capture is not available on this phone: " + e.Message, e);
        }
        if (record.State != State.Initialized)
        {
            try { record.Release(); } catch (Java.Lang.Exception) { }
            throw new InvalidOperationException("audio capture could not start");
        }
        try
        {
            record.StartRecording();
        }
        catch (Exception e)
        {
            try { record.Release(); } catch (Java.Lang.Exception) { }
            throw new InvalidOperationException("audio capture could not start: " + e.Message, e);
        }
        lock (_gate)
        {
            if (_stopped)
            {
                try { record.Release(); } catch (Java.Lang.Exception) { }
                return;
            }
            _record = record;
            _loop = new CancellationTokenSource();
            var ct = _loop.Token;
            _pump = Task.Run(() => PumpAsync(record, ct), CancellationToken.None);
        }
    }

    private async Task PumpAsync(AudioRecord record, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // One 20 ms stereo frame: the system resamples app playback to the requested format, so a blocking read
                // of exactly one frame is the normal case; fill it up if a read comes back short.
                var filled = 0;
                while (filled < _frame.Length && !ct.IsCancellationRequested)
                {
                    int n;
                    try { n = record.Read(_frame, filled, _frame.Length - filled); }
                    catch (Java.Lang.IllegalStateException) { return; }
                    if (n < 0)
                    {
                        Unavailable?.Invoke("audio capture failed");
                        return;
                    }
                    if (n == 0)
                    {
                        await Task.Delay(5, ct).ConfigureAwait(false);
                        continue;
                    }
                    filled += n;
                }
                if (filled < _frame.Length) break;
                if (!_frame.AsSpan().ContainsAnyExcept((short)0)) continue; // a silent 20 ms frame: nothing is sent
                var len = _encoder.Encode(_frame, _packet);
                var now = (long)Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
                // Like the PC's loopback: this frame ended just now, so its first sample is 20 ms earlier.
                var pts = Math.Max(0, now - SoundFormat.FrameMs);
                _packets.Writer.TryWrite(new EncodedAudio(pts, _packet.AsSpan(0, len).ToArray()));
            }
        }
        catch (System.OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception e)
        {
            Unavailable?.Invoke("audio capture failed: " + e.Message);
        }
    }

    public ValueTask<EncodedAudio> NextAsync(CancellationToken ct) => _packets.Reader.ReadAsync(ct);

    public void Stop()
    {
        AudioRecord? record;
        CancellationTokenSource? loop;
        Task? pump;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            record = _record;
            loop = _loop;
            pump = _pump;
            _record = null;
            _loop = null;
            _pump = null;
        }
        try { loop?.Cancel(); } catch (ObjectDisposedException) { }
        // Stop unblocks the reader before the record is released (its pump may be waiting inside Read).
        try { record?.Stop(); } catch (Java.Lang.IllegalStateException) { }
        if (pump != null)
        {
            try { pump.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
        }
        try { record?.Release(); } catch (Java.Lang.Exception) { }
        loop?.Dispose();
        _packets.Writer.TryComplete();
    }
}
