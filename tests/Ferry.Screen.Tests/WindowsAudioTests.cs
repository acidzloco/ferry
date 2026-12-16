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
        public bool Started, Disposed;
        public void Start() => Started = true;
        public void Dispose() => Disposed = true;
        public void Raise(float[] interleaved, bool silentFlag = false) => Data?.Invoke(MemoryMarshal.AsBytes(interleaved.AsSpan()).ToArray(), silentFlag);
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
}
