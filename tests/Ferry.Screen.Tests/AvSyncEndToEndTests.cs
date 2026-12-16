using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Sound;
using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;

namespace Ferry.Screen.Tests;

/// <summary>
/// Picture and sound through the real host and client (TLS on loopback), every timestamp on one fake clock: a "flash"
/// frame and a click every 500 ms, the viewer's display 0–150 ms late. Where the click plays against where the flash
/// shows is the lip-sync the owner sees. No wall clock in any measurement.
/// </summary>
public class AvSyncEndToEndTests(ITestOutputHelper output)
{
    private const int StepMs = 20, BeatMs = 500;

    private sealed class Counts
    {
        public int VideoMade, AudioMade, VideoSeen, AudioSeen;
    }

    private static long Abs(FakeTimeProvider clock, DateTimeOffset epoch) => (long)(clock.GetUtcNow() - epoch).TotalMilliseconds;

    /// <summary>A frame for each 20 ms of the clock, available at its own time; byte 0 = 1 on the beat ("flash").</summary>
    private sealed class ClockVideo(FakeTimeProvider clock, DateTimeOffset epoch, Counts counts) : IScreenSource
    {
        private long _start, _next;
        private bool _first = true;

        public VideoConfig Start(ScreenScope scope, int maxBitrate)
        {
            _start = _next = Abs(clock, epoch);
            return new VideoConfig("h264", 1280, 720, 50, maxBitrate);
        }

        public async ValueTask<EncodedFrame?> NextAsync(CancellationToken ct)
        {
            while (Abs(clock, epoch) < _next) await Task.Delay(1, ct);
            var t = _next;
            _next += StepMs;
            var key = _first;
            _first = false;
            Interlocked.Increment(ref counts.VideoMade);
            return new EncodedFrame(t - _start, key, new byte[] { (byte)(t % BeatMs == 0 ? 1 : 0), 0, 0, 1 });
        }

        public void RequestKeyframe() { }
        public void SetBitrate(int bps) { }
        public void Stop() { }
    }

    /// <summary>20 ms blocks of what the PC plays, each sent once it has played (capture latency); a click on the beat.</summary>
    private sealed class ClockAudio(FakeTimeProvider clock, DateTimeOffset epoch, Counts counts) : IAudioSource
    {
        private readonly OpusFrameEncoder _encoder = new();
        private long _start, _next;
        public event Action<string>? DeviceChanged { add { } remove { } }
        public event Action<string>? Unavailable { add { } remove { } }

        public void Start() => _start = _next = Abs(clock, epoch);

        public async ValueTask<EncodedAudio> NextAsync(CancellationToken ct)
        {
            while (Abs(clock, epoch) < _next + StepMs) await Task.Delay(1, ct);
            var t = _next;
            _next += StepMs;
            var pcm = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
            if (t % BeatMs == 0)
                for (var i = 0; i < AudioFormat.FrameSamples; i++)
                    pcm[2 * i] = pcm[2 * i + 1] = (short)(16000 * Math.Sin(2 * Math.PI * 1000 * i / AudioFormat.SampleRate));
            var packet = new byte[AudioFormat.MaxPacket];
            var n = _encoder.Encode(pcm, packet);
            Interlocked.Increment(ref counts.AudioMade);
            return new EncodedAudio(t - _start, packet.AsMemory(0, n).ToArray());
        }

        public void Stop() { }
    }

    private sealed class PinnedOnly : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(false);
    }

    [Fact]
    public async Task Sound_and_picture_stay_in_sync_end_to_end()
    {
        var clock = new FakeTimeProvider();
        var epoch = clock.GetUtcNow();
        var counts = new Counts();
        await using var host = await ScreenHost.StartAsync(o => { o.ShareSound = true; o.IdleTimeout = TimeSpan.FromSeconds(30); }, clock,
            () => new ClockVideo(clock, epoch, counts), () => new ClockAudio(clock, epoch, counts));
        await using var client = new ScreenClient("127.0.0.1", host.Server.Port, host.Fingerprint, new PinnedOnly(),
            DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Sync test", wantAudio: true);
        var audio = new ScreenAudio(clock) { OutputLatencyMs = 40 }; // as WasapiAudioOutput reports
        var soundOn = false;
        client.AudioStateChanged += s => { audio.OnState(s); soundOn = s.On; };
        client.AudioReceived += a => { audio.OnAudio(a, audio.Now); Interlocked.Increment(ref counts.AudioSeen); };
        await client.ConnectAsync(new ScreenCredentials(ScreenHost.User, ScreenHost.Pass, null), null, CancellationToken.None);

        // The viewer's display: each picture shows 0–150 ms after it arrives (slowly changing, like a busy GPU).
        var toShow = new Queue<(long Pts, long Due, bool Flash)>();
        using var stop = new CancellationTokenSource();
        var receiving = Task.Run(async () =>
        {
            await foreach (var f in client.FramesAsync(stop.Token))
            {
                var now = audio.Now;
                audio.OnVideoArrived(f.PtsMs, now);
                var displayLate = (long)(75 + 75 * Math.Sin(2 * Math.PI * now / 4000.0));
                lock (toShow) toShow.Enqueue((f.PtsMs, now + displayLate, f.Data.Span[0] == 1));
                Interlocked.Increment(ref counts.VideoSeen);
            }
        });

        var flashes = new List<long>();
        var clicks = new List<long>();
        var buffer = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
        var loud = false;
        for (var step = 0; step < 10_000 / StepMs; step++)
        {
            var (video, sound, wasOn) = (Volatile.Read(ref counts.VideoMade), Volatile.Read(ref counts.AudioMade), Volatile.Read(ref soundOn));
            clock.Advance(TimeSpan.FromMilliseconds(StepMs));
            // Real waiting only for the bytes to cross loopback; no measurement uses it.
            // A sound block exists once it has played: wait for one only if sound was already on before this step.
            await WaitUntil(() => Volatile.Read(ref counts.VideoMade) > video && (!wasOn || Volatile.Read(ref counts.AudioMade) > sound)
                && Volatile.Read(ref counts.VideoSeen) == Volatile.Read(ref counts.VideoMade)
                && Volatile.Read(ref counts.AudioSeen) == Volatile.Read(ref counts.AudioMade),
                () => $"step {step}: video {counts.VideoMade}/{counts.VideoSeen}, sound {soundOn} {counts.AudioMade}/{counts.AudioSeen}; clock {Abs(clock, epoch)}; host: {string.Join(" | ", host.Activity)}");
            var now = audio.Now;
            lock (toShow)
                while (toShow.Count > 0 && toShow.Peek().Due <= now)
                {
                    var (pts, due, flash) = toShow.Dequeue();
                    audio.OnVideoShown(pts, due);
                    if (flash) flashes.Add(due);
                }
            audio.Read(buffer);
            var energy = buffer.Max(s => Math.Abs((int)s));
            if (energy > 4000 && !loud) clicks.Add(now + audio.OutputLatencyMs); // heard once through the device
            loud = energy > 4000;
        }
        stop.Cancel();
        try { await receiving; } catch (Exception) { /* stopped */ }

        // Each click against the flash of the same beat (the nearest one), after the first second.
        var offsets = clicks.Where(c => c > 1000).Select(c => c - flashes.MinBy(f => Math.Abs(f - c))).ToList();
        output.WriteLine($"{clicks.Count} clicks, {flashes.Count} flashes; sound minus picture: {string.Join(", ", offsets)} ms");
        Assert.True(offsets.Count >= 15, $"only {offsets.Count} clicks heard");
        Assert.All(offsets, o => Assert.InRange(o, -45, 125));
    }

    private static async Task WaitUntil(Func<bool> condition, Func<string> state)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > 5000) throw new TimeoutException("loopback stalled at " + state());
            await Task.Delay(1);
        }
    }
}
