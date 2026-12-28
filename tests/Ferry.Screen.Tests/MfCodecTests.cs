using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;
using Ferry.Screen.Windows.Capture;
using Ferry.Screen.Windows.Codec;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Screen.Tests;

/// <summary>Synthetic pictures only: a moving gradient with bars and a box, like a desktop with a moving window.</summary>
internal static class TestPattern
{
    public static byte[] Bgra(int w, int h, int frame, bool noise = false)
    {
        var b = new byte[w * h * 4];
        var rng = new Random(frame);
        var boxX = (frame * 7) % Math.Max(1, w - 64);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var inBox = x >= boxX && x < boxX + 64 && y >= h / 3 && y < h / 3 + 64;
                b[i] = (byte)(inBox ? 230 : (x * 255 / w));
                b[i + 1] = (byte)(inBox ? 40 : (y * 255 / h));
                b[i + 2] = (byte)(((x / 32) & 1) == 1 ? 200 : 60);
                if (noise) { b[i] ^= (byte)rng.Next(256); b[i + 1] ^= (byte)rng.Next(256); }
                b[i + 3] = 255;
            }
        return b;
    }

    public static byte[] Nv12Of(byte[] bgra, int w, int h)
    {
        var n = new byte[Nv12.Size(w, h)];
        Nv12.FromBgra(bgra, w, h, w * 4, n);
        return n;
    }

    public static double Psnr(byte[] a, byte[] b)
    {
        double sum = 0;
        long n = 0;
        for (var i = 0; i < a.Length; i += 4)
            for (var c = 0; c < 3; c++) { var d = a[i + c] - b[i + c]; sum += d * d; n++; }
        return sum == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / (sum / n));
    }
}

public class Nv12ToBgraTests
{
    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(0, 255, 0)]
    [InlineData(0, 0, 255)]
    [InlineData(255, 255, 255)]
    [InlineData(20, 120, 220)]
    public void Round_trip_of_solid_colours_is_close(byte r, byte g, byte b)
    {
        const int w = 4, h = 4;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++) { bgra[i * 4] = b; bgra[i * 4 + 1] = g; bgra[i * 4 + 2] = r; bgra[i * 4 + 3] = 255; }
        var back = new byte[w * h * 4];
        Nv12.ToBgra(TestPattern.Nv12Of(bgra, w, h), w, h, w, h, back);
        for (var i = 0; i < w * h; i++)
        {
            Assert.InRange(back[i * 4], b - 3, b + 3);
            Assert.InRange(back[i * 4 + 1], g - 3, g + 3);
            Assert.InRange(back[i * 4 + 2], r - 3, r + 3);
            Assert.Equal(255, back[i * 4 + 3]);
        }
    }
}

public class MfCodecTests
{
    [Fact]
    public void A_picture_that_is_ready_late_does_not_hold_up_the_next_one()
    {
        // A busy graphics card finishes a picture after Encode stopped waiting for it. The encoder asks for no new input
        // until that picture is taken, so waiting for the request first was half a second of nothing, seen as "locked".
        if (!MfH264Encoder.HardwareAvailable) return;
        const int w = 640, h = 360;
        using var enc = new MfH264Encoder(w, h, 30, 2_000_000);
        if (!enc.IsHardware) return;
        enc.OutputWaitMs = 0;
        var times = new List<long>();
        var got = 0;
        for (var i = 0; i < 20; i++)
        {
            var nv12 = TestPattern.Nv12Of(TestPattern.Bgra(w, h, i), w, h);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (enc.Encode(nv12, i * 33) != null) got++;
            times.Add(sw.ElapsedMilliseconds);
        }
        // It used to be every other picture; a crowded PC can still make a few slow.
        Assert.True(times.Count(t => t >= 400) < 5, $"ms per picture: {string.Join(' ', times)}");
        Assert.True(got >= 15, $"only {got} of 20 pictures came out");
    }

    [Fact]
    public void A_hardware_encoder_finishes_its_work_before_it_goes_away()
    {
        // NVIDIA's went on working on Windows' threads after it was closed and took the whole program down with it.
        if (!MfH264Encoder.HardwareAvailable) return;
        var closing = new List<long>();
        for (var i = 0; i < 15; i++)
        {
            var enc = new MfH264Encoder(W, H, Fps, 2_000_000) { OutputWaitMs = 0 };
            if (!enc.IsHardware) { enc.Dispose(); return; }
            for (var f = 0; f < i % 4; f++) enc.Encode(TestPattern.Nv12Of(TestPattern.Bgra(W, H, f), W, H), f * 50);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            enc.Dispose();
            closing.Add(sw.ElapsedMilliseconds);
            enc.Dispose(); // twice does nothing
        }
        // It hears that the work is done; it doesn't just wait the full second.
        Assert.True(closing.Count(t => t < 900) >= 10, $"ms to close: {string.Join(' ', closing)}");
    }

    private const int W = 640, H = 360, Fps = 20;

    public static TheoryData<bool> Kinds()
    {
        var d = new TheoryData<bool> { false };
        if (MfH264Encoder.HardwareAvailable) d.Add(true);
        return d;
    }

    private static MfH264Encoder Encoder(bool hardware, int bitrate = 2_000_000, int w = W, int h = H) =>
        hardware ? new MfH264Encoder(w, h, Fps, bitrate) : new MfH264Encoder(w, h, Fps, bitrate, EncoderChoice.SoftwareOnly);

    private static List<EncodedFrame> EncodeAll(MfH264Encoder enc, int count, int w = W, int h = H, int first = 0,
        bool noise = false, Action<int>? before = null)
    {
        var outs = new List<EncodedFrame>();
        for (var i = first; i < first + count; i++)
        {
            before?.Invoke(i);
            if (enc.Encode(TestPattern.Nv12Of(TestPattern.Bgra(w, h, i, noise), w, h), i * 1000L / Fps) is { } f) outs.Add(f);
        }
        outs.AddRange(enc.Drain());
        return outs;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Round_trip_of_60_frames_is_at_least_30_db(bool hardware)
    {
        using var enc = Encoder(hardware);
        Assert.Equal(hardware, enc.IsHardware);
        var frames = EncodeAll(enc, 60);
        Assert.InRange(frames.Count, 58, 60);
        Assert.True(frames[0].Key);
        Assert.Equal(frames.Select(f => f.PtsMs).OrderBy(p => p), frames.Select(f => f.PtsMs));

        using var dec = new MfH264Decoder();
        var decoded = 0;
        foreach (var f in frames)
        {
            if (dec.Decode(f) is not { } d) continue;
            decoded++;
            Assert.Equal((W, H), (d.Width, d.Height));
            var psnr = TestPattern.Psnr(TestPattern.Bgra(W, H, (int)(d.PtsMs * Fps / 1000)), d.Bgra);
            Assert.True(psnr >= 30, $"frame {d.PtsMs} ms: {psnr:F1} dB");
        }
        Assert.InRange(decoded, 55, 60);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Keyframes_come_every_two_seconds_and_on_request(bool hardware)
    {
        using var enc = Encoder(hardware);
        var frames = EncodeAll(enc, 60, before: i => { if (i == 10) enc.ForceKeyframe(); });
        var keys = frames.Where(f => f.Key).Select(f => (int)(f.PtsMs * Fps / 1000)).ToList();
        Assert.Contains(0, keys);
        Assert.Contains(10, keys);
        Assert.Contains(keys, k => k is >= 40 and <= 50); // GOP = fps x 2 = 40 frames (counted from frame 0 or the forced key)
        Assert.DoesNotContain(keys, k => k is >= 1 and <= 9 or >= 11 and <= 39);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Lowering_the_bitrate_makes_frames_smaller(bool hardware)
    {
        using var enc = Encoder(hardware, 4_000_000);
        var high = EncodeAll(enc, 30, noise: true).Where(f => !f.Key).Average(f => f.Data.Length);
        enc.SetBitrate(500_000);
        var low = EncodeAll(enc, 30, first: 30, noise: true).Skip(5).Where(f => !f.Key).Average(f => f.Data.Length);
        Assert.True(low < high * 0.5, $"high {high:F0} B/frame, low {low:F0} B/frame");
    }

    [Fact]
    public void The_decoder_follows_a_resolution_change()
    {
        using var dec = new MfH264Decoder();
        using (var a = Encoder(false))
            foreach (var f in EncodeAll(a, 10))
                if (dec.Decode(f) is { } d) Assert.Equal((W, H), (d.Width, d.Height));
        var sizes = new List<(int, int)>();
        using (var b = Encoder(false, w: 320, h: 240))
            foreach (var f in EncodeAll(b, 10, 320, 240, first: 10))
                if (dec.Decode(f) is { } d) { sizes.Add((d.Width, d.Height)); Assert.True(TestPattern.Psnr(TestPattern.Bgra(320, 240, (int)(d.PtsMs * Fps / 1000)), d.Bgra) >= 30); }
        Assert.InRange(sizes.Count, 8, 10);
        Assert.All(sizes, s => Assert.Equal((320, 240), s));
    }

    [Fact]
    public void Without_a_usable_hardware_encoder_it_falls_back_to_software_and_says_so()
    {
        using var none = new MfH264Encoder(W, H, Fps, 2_000_000, EncoderChoice.Auto, hardwareCandidates: () => []);
        Assert.False(none.IsHardware);
        Assert.Contains("software", none.Description, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(EncodeAll(none, 3).FirstOrDefault());

        using var broken = new MfH264Encoder(W, H, Fps, 2_000_000, EncoderChoice.Auto,
            hardwareCandidates: () => [() => throw new InvalidOperationException("driver says no")]);
        Assert.False(broken.IsHardware);
        Assert.Contains("software", broken.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hardware encoder failed", broken.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Garbage_input_to_the_decoder_is_skipped_not_thrown()
    {
        using var dec = new MfH264Decoder();
        Assert.Null(dec.Decode(new EncodedFrame(0, false, new byte[] { 0, 0, 0, 1, 0x41, 1, 2, 3, 4, 5 })));
        using var enc = Encoder(false);
        var good = EncodeAll(enc, 5).Select(f => dec.Decode(f)).Count(d => d != null);
        Assert.InRange(good, 4, 5);
    }
}

public class WindowsScreenSourceTests
{
    private sealed class FakeFrames(int w, int h) : IFrameProvider
    {
        public int Width => w;
        public int Height => h;
        public bool Locked;
        public bool Disposed;
        public int Calls;
        public event Action<string>? Unavailable { add { } remove { } }
        public CapturedFrame? Next(TimeSpan timeout) => Locked ? null : new CapturedFrame(TestPattern.Bgra(w, h, Calls++), w, h);
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task Streams_h264_at_the_capture_size_with_key_on_request()
    {
        var frames = new FakeFrames(320, 240);
        var source = new WindowsScreenSource(fps: 30, providerFactory: _ => frames, choice: EncoderChoice.SoftwareOnly);
        var config = source.Start(ScreenScope.AllMonitors, 1_000_000);
        Assert.Equal(new VideoConfig("h264", 320, 240, 30, 1_000_000), config);

        var got = new List<EncodedFrame>();
        for (var i = 0; i < 6; i++)
            if (await source.NextAsync(CancellationToken.None) is { } f) got.Add(f);
        Assert.True(got[0].Key);
        Assert.All(got.Skip(1), f => Assert.False(f.Key));
        source.RequestKeyframe();
        source.SetBitrate(600_000);
        EncodedFrame? next = null;
        for (var i = 0; i < 3 && next == null; i++) next = await source.NextAsync(CancellationToken.None);
        Assert.True(next!.Key);
        Assert.True(next.PtsMs > got[^1].PtsMs);
        source.Stop();
        Assert.True(frames.Disposed);
    }

    [Fact]
    public async Task While_the_screen_is_unavailable_it_waits_a_frame_and_returns_null()
    {
        var time = new FakeTimeProvider();
        var frames = new FakeFrames(320, 240) { Locked = true };
        var source = new WindowsScreenSource(fps: 10, providerFactory: _ => frames, choice: EncoderChoice.SoftwareOnly, time: time);
        source.Start(ScreenScope.AllMonitors, 1_000_000);
        var first = source.NextAsync(CancellationToken.None).AsTask();
        Assert.Null(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        var second = source.NextAsync(CancellationToken.None).AsTask();
        await Task.Delay(100);
        Assert.False(second.IsCompleted); // paced: no busy loop
        time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Null(await second.WaitAsync(TimeSpan.FromSeconds(5)));
        source.Stop();
    }

    [Fact]
    public async Task Stop_cancels_a_waiting_next()
    {
        var time = new FakeTimeProvider();
        var source = new WindowsScreenSource(fps: 10, providerFactory: _ => new FakeFrames(320, 240) { Locked = true },
            choice: EncoderChoice.SoftwareOnly, time: time);
        source.Start(ScreenScope.AllMonitors, 1_000_000);
        await source.NextAsync(CancellationToken.None);
        using var cts = new CancellationTokenSource();
        var waiting = source.NextAsync(cts.Token).AsTask();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        source.Stop();
    }
}

public class ScreenLockSignalTests
{
    [Fact]
    public void Windows_source_reports_lock_from_the_secure_screen_check()
    {
        var showing = true;
        IScreenSource source = new Ferry.Screen.Windows.Codec.WindowsScreenSource(fps: 10,
            providerFactory: _ => throw new InvalidOperationException("not started"), userDesktopShowing: () => showing);
        Assert.False(source.ScreenLocked);
        showing = false;
        Assert.True(source.ScreenLocked);
    }

    [Fact]
    public void A_source_that_cannot_tell_is_never_locked()
    {
        IScreenSource source = new Ferry.Screen.Tests.TestUtil.FakeScreenSource(new Ferry.Screen.Tests.TestUtil.FakeSourceLog());
        Assert.False(source.ScreenLocked);
    }
}
