using System.Runtime.InteropServices;
using Ferry.Screen.Host;
using Ferry.Screen.Sound;
using Ferry.Screen.Windows.Sound;
using Microsoft.Extensions.Time.Testing;
using NAudio.CoreAudioApi;

namespace Ferry.Screen.Tests;

/// <summary>Fakes only: no real device is opened, nothing is recorded.</summary>
public class WindowsAudioTests
{
    private sealed class FakeCapture(int rate, int channels, string name = "Speakers") : ILoopbackCapture
    {
        public LoopbackFormat Format { get; } = new(rate, channels, IsFloat: true, Bits: 32);
        public string DeviceName => name;
        public event Action<ReadOnlyMemory<byte>, bool>? Data;
        public event Action<Exception?>? Stopped;
        public bool Started, Disposed;
        public float SoftwareVolumeScalar { get; set; } = 1f;
        public Exception? FailStart { get; init; }
        public void Start() { if (FailStart != null) throw FailStart; Started = true; }
        public void Dispose() => Disposed = true;
        public void Raise(float[] interleaved, bool silentFlag = false) => Data?.Invoke(MemoryMarshal.AsBytes(interleaved.AsSpan()).ToArray(), silentFlag);
        public void RaiseStopped(Exception? e) => Stopped?.Invoke(e);
    }

    /// <summary>Like WASAPI: a capture thread delivers buffers; Dispose joins it, and one buffer already on its way is
    /// still delivered after the stop is asked for.</summary>
    private sealed class ThreadedCapture : ILoopbackCapture
    {
        private volatile bool _stop;
        private Thread? _thread;
        public LoopbackFormat Format { get; } = new(48000, 2, IsFloat: true, Bits: 32);
        public string DeviceName => "Speakers";
        public event Action<ReadOnlyMemory<byte>, bool>? Data;
        public event Action<Exception?>? Stopped { add { } remove { } }

        public void Start()
        {
            _thread = new Thread(() =>
            {
                var buffer = new byte[480 * 2 * 4];
                while (!_stop) { Data?.Invoke(buffer, false); Thread.Sleep(1); }
                Data?.Invoke(buffer, false); // the pending buffer
            }) { IsBackground = true };
            _thread.Start();
        }

        public void Dispose()
        {
            _stop = true;
            _thread?.Join();
        }
    }

    private sealed class FakeNotifier : IEndpointNotifier
    {
        public event Action? DefaultRenderChanged;
        public void Fire() => DefaultRenderChanged?.Invoke();
        public void Dispose() { }
    }

    /// <summary><paramref name="ms"/> of a 1 kHz tone at -12 dBFS on L/R (other channels silent), from sample <paramref name="from"/>.</summary>
    private static float[] Tone(int rate, int channels, int ms, ref long from)
    {
        var frames = rate * ms / 1000;
        var data = new float[frames * channels];
        for (var i = 0; i < frames; i++, from++)
        {
            var v = (float)(0.25 * Math.Sin(2 * Math.PI * 1000 * from / rate));
            data[i * channels] = v;
            data[i * channels + 1] = v;
        }
        return data;
    }

    [Fact]
    public void Converter_44100_5_1_float_gives_48k_stereo_frames()
    {
        var c = new PcmConverter(44100, 6);
        long pos = 0;
        var frames = new List<short[]>();
        for (var chunk = 0; chunk < 100; chunk++) // 1 s in 10 ms chunks
        {
            c.Push(Tone(44100, 6, 10, ref pos));
            var f = new short[AudioFormat.FrameSamples * 2];
            while (c.TryTakeFrame(f)) frames.Add((short[])f.Clone());
        }
        Assert.InRange(frames.Count, 49, 50);
        var tail = frames.Skip(5).SelectMany(f => f).Select(v => (double)v).ToArray();
        var rms = Math.Sqrt(tail.Average(v => v * v));
        var expected = 0.25 / Math.Sqrt(2) * 32767; // L and R both carry the tone; centre is silent
        Assert.InRange(20 * Math.Log10(rms / expected), -1.0, 1.0);
    }

    private static short[] Convert(PcmConverter c, float[] data, int channels)
    {
        for (var at = 0; at < data.Length; at += 480 * channels) c.Push(data.AsSpan(at, Math.Min(480 * channels, data.Length - at)));
        var all = new List<short>();
        var f = new short[AudioFormat.FrameSamples * 2];
        while (c.TryTakeFrame(f)) all.AddRange(f);
        return [.. all];
    }

    [Theory]
    [InlineData(4, 0x33, false)]  // front and back: a PlayStation controller, vibration on the last two
    [InlineData(4, 0, false)]
    [InlineData(4, 0x107, true)]  // front, centre, back centre
    [InlineData(6, 0x3F, true)]
    [InlineData(6, 0, true)]
    [InlineData(8, 0x63F, true)]
    public void Only_a_real_centre_is_mixed_in(int channels, int mask, bool centre)
    {
        var data = new float[4800 * channels];
        for (var i = 0; i < 4800; i++) data[i * channels + 2] = (float)(0.8 * Math.Sin(2 * Math.PI * 60 * i / 48000)); // only the third channel
        var pcm = Convert(new PcmConverter(48000, channels, mask), data, channels);
        Assert.Equal(centre, pcm.Any(v => v != 0));
    }

    [Fact]
    public void A_bang_over_full_scale_is_turned_down_not_cut_off_and_the_rest_is_untouched()
    {
        // Loud music just below full scale, then a 60 Hz bang of one and a half times full scale, then the music again.
        var data = new float[48000 * 2 * 2];
        for (var i = 0; i < 96000; i++)
        {
            var v = i is >= 24000 and < 38400 ? 1.5 * Math.Sin(2 * Math.PI * 60 * i / 48000) : 0.95 * Math.Sin(2 * Math.PI * 440 * i / 48000);
            data[2 * i] = data[2 * i + 1] = (float)v;
        }
        var c = new PcmConverter(48000, 2);
        var pcm = Convert(c, data, 2);
        for (var i = 0; i < 23000 * 2; i++) Assert.Equal((short)Math.Clamp(MathF.Round(data[i] * 32767f), -32768, 32767), pcm[i]);
        Assert.All(pcm, v => Assert.InRange(v, -32700, 32700));
        // Still a sine: next to nothing at three times its pitch (cut off flat it is over 10 %).
        double At(double hz)
        {
            double s = 0, k = 0;
            for (var i = 28800; i < 38400; i++) { s += pcm[2 * i] * Math.Sin(2 * Math.PI * hz * i / 48000); k += pcm[2 * i] * Math.Cos(2 * Math.PI * hz * i / 48000); }
            return Math.Sqrt(s * s + k * k);
        }
        Assert.InRange(At(180) / At(60), 0, 0.05);
        Assert.Equal((short)Math.Round(data[90000 * 2] * 32767f), pcm[90000 * 2]); // and it lets go again
        Assert.Contains("loudest 1.50", c.Levels.Describe());
        Assert.DoesNotContain(" 0 over", c.Levels.Describe());
    }

    [Fact]
    public void Zero_buffers_send_nothing()
    {
        var cap = new FakeCapture(48000, 2);
        var src = new WasapiLoopbackSource(() => cap, new FakeNotifier(), new FakeTimeProvider());
        src.Start();
        for (var i = 0; i < 50; i++) cap.Raise(new float[480 * 2]);            // zero-filled
        for (var i = 0; i < 50; i++) cap.Raise(new float[480 * 2], silentFlag: true); // flagged silent
        Assert.Equal(0, src.Stats.Packets);
        Assert.Equal(100, src.Stats.SilentBuffers);
        src.Stop();
    }

    [Fact]
    public async Task Short_buffers_half_flagged_silent_still_make_a_packet_every_20_ms()
    {
        // The owner's PC: 5 ms loopback buffers, every other one flagged Silent while a video plays.
        var clock = new FakeTimeProvider();
        var cap = new FakeCapture(48000, 2);
        var src = new WasapiLoopbackSource(() => cap, new FakeNotifier(), clock);
        src.Start();
        long pos = 0;
        for (var i = 0; i < 200; i++) // 1 s
        {
            clock.Advance(TimeSpan.FromMilliseconds(5));
            if (i % 2 == 0) cap.Raise(Tone(48000, 2, 5, ref pos));
            else { cap.Raise(new float[240 * 2], silentFlag: true); pos += 240; }
        }
        Assert.Equal(50, src.Stats.Packets);
        var packets = new List<EncodedAudio>();
        for (var i = 0; i < 50; i++) packets.Add(await src.NextAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(Enumerable.Range(0, 50).Select(i => i * 20L), packets.Select(p => p.PtsMs));
        src.Stop();
    }

    [Fact]
    public void Sound_then_silence_then_sound_skips_only_the_silent_frames()
    {
        var clock = new FakeTimeProvider();
        var cap = new FakeCapture(48000, 2);
        var src = new WasapiLoopbackSource(() => cap, new FakeNotifier(), clock);
        src.Start();
        long pos = 0;
        void Feed(int ms, bool sound)
        {
            for (var i = 0; i < ms / 5; i++)
            {
                clock.Advance(TimeSpan.FromMilliseconds(5));
                if (sound) cap.Raise(Tone(48000, 2, 5, ref pos));
                else { cap.Raise(new float[240 * 2], silentFlag: true); pos += 240; }
            }
        }
        Feed(200, true);   // 10 frames
        Feed(1000, false); // a pause in the video: nothing sent
        Feed(200, true);   // 10 frames
        Assert.InRange(src.Stats.Packets, 20, 21); // the frame where sound fades into silence may carry a tail
        src.Stop();
    }

    [Fact]
    public void Missing_callbacks_send_nothing()
    {
        var src = new WasapiLoopbackSource(() => new FakeCapture(48000, 2), new FakeNotifier(), new FakeTimeProvider());
        src.Start();
        Assert.Equal(0, src.Stats.Packets);
        Assert.Equal(0, src.Stats.Callbacks);
        src.Stop();
    }

    [Fact]
    public async Task Sound_becomes_20_ms_packets_stamped_from_start()
    {
        var clock = new FakeTimeProvider();
        var cap = new FakeCapture(48000, 2);
        var src = new WasapiLoopbackSource(() => cap, new FakeNotifier(), clock);
        src.Start();
        long pos = 0;
        for (var i = 0; i < 10; i++) { clock.Advance(TimeSpan.FromMilliseconds(10)); cap.Raise(Tone(48000, 2, 10, ref pos)); }
        var packets = new List<EncodedAudio>();
        for (var i = 0; i < 5; i++) packets.Add(await src.NextAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([0L, 20, 40, 60, 80], packets.Select(p => p.PtsMs));
        Assert.All(packets, p => Assert.InRange(p.Data.Length, 1, AudioFormat.MaxPacket));
        src.Stop();
    }

    [Fact]
    public async Task Default_device_change_restarts_capture_and_keeps_pts()
    {
        var clock = new FakeTimeProvider();
        var notifier = new FakeNotifier();
        var opened = new List<FakeCapture>();
        var src = new WasapiLoopbackSource(() => { var c = new FakeCapture(48000, 2, $"Device {opened.Count + 1}"); opened.Add(c); return c; }, notifier, clock);
        var changes = new List<string>();
        src.DeviceChanged += changes.Add;
        src.Start();
        long pos = 0;
        for (var i = 0; i < 4; i++) { clock.Advance(TimeSpan.FromMilliseconds(10)); opened[^1].Raise(Tone(48000, 2, 10, ref pos)); }
        var before = await src.NextAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        await src.NextAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        notifier.Fire(); // headphones plugged in
        Assert.Equal(2, opened.Count);
        Assert.True(opened[0].Disposed);
        Assert.Equal(["Device 2"], changes);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        for (var i = 0; i < 2; i++) { clock.Advance(TimeSpan.FromMilliseconds(10)); opened[^1].Raise(Tone(48000, 2, 10, ref pos)); }
        var after = await src.NextAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(after.PtsMs > before.PtsMs + 500, $"{before.PtsMs} -> {after.PtsMs}"); // same clock, no reset
        src.Stop();
    }

    [Fact]
    public async Task Stop_while_the_capture_thread_delivers_does_not_deadlock()
    {
        var src = new WasapiLoopbackSource(() => new ThreadedCapture(), new FakeNotifier(), new FakeTimeProvider());
        src.Start();
        await Task.Delay(30, CancellationToken.None); // buffers flowing
        await Task.Run(src.Stop, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
    }

    [Fact]
    public void A_device_change_that_fails_to_start_makes_sound_unavailable_without_throwing()
    {
        var notifier = new FakeNotifier();
        var opened = 0;
        var src = new WasapiLoopbackSource(() => ++opened == 1 ? new FakeCapture(48000, 2)
            : new FakeCapture(48000, 2) { FailStart = new COMException("AUDCLNT_E_DEVICE_IN_USE", unchecked((int)0x8889000A)) },
            notifier, new FakeTimeProvider());
        var reasons = new List<string>();
        src.Unavailable += reasons.Add;
        src.Start();
        notifier.Fire(); // headphones plugged in, but the new endpoint can't start yet
        Assert.Equal(["sound device could not start"], reasons);
        src.Stop();
    }

    [Fact]
    public void A_capture_stopped_by_windows_reopens_on_the_default_device()
    {
        var opened = new List<FakeCapture?>();
        var src = new WasapiLoopbackSource(() =>
        {
            FakeCapture? c = opened.Count < 2 ? new FakeCapture(48000, 2) : null;
            opened.Add(c);
            return c;
        }, new FakeNotifier(), new FakeTimeProvider(), post: a => a());
        var reasons = new List<string>();
        src.Unavailable += reasons.Add;
        src.Start();
        opened[0]!.RaiseStopped(new COMException("AUDCLNT_E_DEVICE_INVALIDATED", unchecked((int)0x88890004))); // format changed
        Assert.Equal(2, opened.Count); // reopened
        Assert.Empty(reasons);
        opened[1]!.RaiseStopped(new COMException("AUDCLNT_E_DEVICE_INVALIDATED", unchecked((int)0x88890004)));
        Assert.Equal(3, opened.Count);
        Assert.Equal(["no output device"], reasons); // logged once by the host
        opened[0]!.RaiseStopped(null); // a stale capture's normal stop is ignored
        Assert.Equal(3, opened.Count);
        src.Stop();
    }

    [Fact]
    public void A_device_that_keeps_failing_is_given_up_on()
    {
        var opened = new List<FakeCapture>();
        var src = new WasapiLoopbackSource(() => { var c = new FakeCapture(48000, 2); opened.Add(c); return c; },
            new FakeNotifier(), new FakeTimeProvider(), post: a => a());
        var reasons = new List<string>();
        src.Unavailable += reasons.Add;
        src.Start();
        for (var i = 0; i < 4; i++) opened[^1].RaiseStopped(new COMException("AUDCLNT_E_DEVICE_INVALIDATED"));
        Assert.Equal(4, opened.Count); // 3 reopens, then no more
        Assert.Equal(["sound device keeps failing"], reasons);
        src.Stop();
    }

    [Fact]
    public void No_render_device_raises_unavailable()
    {
        var src = new WasapiLoopbackSource(() => null, new FakeNotifier(), new FakeTimeProvider());
        var reasons = new List<string>();
        src.Unavailable += reasons.Add;
        src.Start();
        Assert.Equal(["no output device"], reasons);
        src.Stop();
    }

    [Fact]
    public void Source_never_opens_a_capture_endpoint()
    {
        var asked = new List<DataFlow>();
        var capture = NaudioLoopback.Open((flow, _) => { asked.Add(flow); return null; });
        Assert.Null(capture);
        Assert.Equal([DataFlow.Render], asked); // the speakers' mix, never a microphone (DataFlow.Capture)
    }

    [Fact]
    public async Task Full_level_compensates_software_volume_when_enabled()
    {
        var capture = new FakeCapture(48000, 2) { SoftwareVolumeScalar = 0.25f };
        var src = new WasapiLoopbackSource(() => capture, new FakeNotifier(), new FakeTimeProvider());
        src.Start();

        long pos = 0;
        var quiet = Tone(48000, 2, 20, ref pos);
        for (var i = 0; i < quiet.Length; i++) quiet[i] *= 0.25f;

        // Off by default: stays quiet (~-18 dBFS for 0.5 * 0.25)
        capture.Raise(quiet);
        var pOff = await src.NextAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var dec = new OpusFrameDecoder();
        var pcmOff = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
        dec.Decode(pOff.Data.Span, pcmOff);
        var peakOff = pcmOff.Max(s => Math.Abs((int)s));

        // On: divides by 0.25 -> ~4x louder
        src.FullLevel = true;
        capture.Raise(quiet);
        var pOn = await src.NextAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var pcmOn = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
        dec.Decode(pOn.Data.Span, pcmOn);
        var peakOn = pcmOn.Max(s => Math.Abs((int)s));

        Assert.True(peakOn > peakOff * 3, $"expected full-level peak ({peakOn}) > 3x off peak ({peakOff})");
        src.Stop();
    }

    [Fact]
    public async Task Full_level_skips_volume_near_zero()
    {
        var capture = new FakeCapture(48000, 2) { SoftwareVolumeScalar = 0.005f };
        var src = new WasapiLoopbackSource(() => capture, new FakeNotifier(), new FakeTimeProvider()) { FullLevel = true };
        src.Start();
        long pos = 0;
        var samples = Tone(48000, 2, 20, ref pos);
        for (var i = 0; i < samples.Length; i++) samples[i] *= 0.1f;
        capture.Raise(samples);
        var pkt = await src.NextAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var pcm = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
        new OpusFrameDecoder().Decode(pkt.Data.Span, pcm);
        var peak = pcm.Max(s => Math.Abs((int)s));
        // If 0.005f had been inverted (200x), it would clip to 32767; skipped -> unboosted (~840)
        Assert.InRange(peak, 400, 2500);
        src.Stop();
    }
}
