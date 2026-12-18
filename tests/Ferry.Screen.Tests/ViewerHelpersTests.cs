using Ferry.Screen.Host;
using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Viewer;
using Ferry.Screen.Windows.Codec;

namespace Ferry.Screen.Tests;

public class ViewerHelpersTests
{
    private static List<EncodedFrame> EncodeSome(int count = 5)
    {
        const int w = 320, h = 240;
        using var enc = new MfH264Encoder(w, h, 30, 1_000_000, EncoderChoice.SoftwareOnly);
        var outs = new List<EncodedFrame>();
        for (var i = 0; i < count; i++)
            if (enc.Encode(TestPattern.Nv12Of(TestPattern.Bgra(w, h, i), w, h), i * 33L) is { } f) outs.Add(f);
        outs.AddRange(enc.Drain());
        return outs;
    }

    [Fact]
    public void Units_and_parameter_sets_come_from_a_real_keyframe()
    {
        var key = EncodeSome()[0].Data.ToArray();
        Assert.True(AnnexB.HasIdr(key));
        var ps = AnnexB.ParameterSets(key);
        Assert.NotNull(ps);
        Assert.Equal(new byte[] { 0, 0, 0, 1 }, ps!.Value.Sps[..4]);
        Assert.Equal(7, ps.Value.Sps[4] & 0x1F);
        Assert.Equal(8, ps.Value.Pps[4] & 0x1F);
        Assert.Contains(AnnexB.Units(key), u => u.Type == 5);
    }

    [Fact]
    public void A_p_frame_has_no_idr_and_no_parameter_sets()
    {
        var p = EncodeSome()[1].Data.ToArray();
        Assert.False(AnnexB.HasIdr(p));
        Assert.Null(AnnexB.ParameterSets(p));
    }

    [Fact]
    public void A_stream_splits_back_into_its_frames()
    {
        var frames = EncodeSome(8);
        var stream = frames.SelectMany(f => f.Data.ToArray()).ToArray();
        var units = AnnexB.AccessUnits(stream);
        Assert.Equal(frames.Count, units.Count);
        for (var i = 0; i < frames.Count; i++) Assert.Equal(frames[i].Data.ToArray(), units[i]);
    }

    [Fact]
    public void Gate_drops_frames_until_an_idr_and_again_after_reset()
    {
        var f = EncodeSome();
        var (idr, p) = (f[0], f[1]);
        var gate = new KeyframeGate();
        Assert.True(gate.NeedsKeyframe);
        Assert.False(gate.Accept(p));
        Assert.True(gate.Accept(idr));
        Assert.False(gate.NeedsKeyframe);
        Assert.True(gate.Accept(p));
        gate.Reset();
        Assert.True(gate.NeedsKeyframe);
        Assert.False(gate.Accept(p));
        Assert.True(gate.Accept(idr));
    }

    [Fact]
    public void Swizzle_swaps_red_and_blue_and_honours_the_source_stride()
    {
        const int w = 3, h = 2, stride = 16;
        var src = new byte[stride * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * stride + x * 4;
                (src[i], src[i + 1], src[i + 2], src[i + 3]) = ((byte)(10 * y + x), 100, 200, 255); // R G B A
            }
        var dst = new byte[w * h * 4];
        PixelSwizzle.RgbaToBgra(src, stride, dst, w, h);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                Assert.Equal(new byte[] { 200, 100, (byte)(10 * y + x), 255 }, dst[o..(o + 4)]);
            }
    }

    [Fact]
    public void Swizzle_of_a_wide_row_matches_the_scalar_result()
    {
        const int w = 37, h = 3, stride = w * 4 + 8;
        var src = new byte[stride * h];
        new Random(1).NextBytes(src);
        var dst = new byte[w * h * 4];
        PixelSwizzle.RgbaToBgra(src, stride, dst, w, h);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var s = y * stride + x * 4; var d = (y * w + x) * 4;
                Assert.Equal((src[s + 2], src[s + 1], src[s], src[s + 3]), (dst[d], dst[d + 1], dst[d + 2], dst[d + 3]));
            }
    }

    private sealed class RecordingSink : IPcmSink
    {
        public readonly List<short[]> Writes = [];
        public void Write(ReadOnlySpan<short> samples) { lock (Writes) Writes.Add(samples.ToArray()); Thread.Sleep(1); }
        public int Count { get { lock (Writes) return Writes.Count; } }
        public short[] Last { get { lock (Writes) return Writes[^1]; } }
    }

    private static void WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition()) { if (DateTime.UtcNow > until) throw new TimeoutException(); Thread.Sleep(2); }
    }

    [Fact]
    public void Pump_pulls_at_frame_size_and_writes_silence_when_muted()
    {
        var sizes = new List<int>();
        var reads = 0;
        int Read(Memory<short> m) { lock (sizes) sizes.Add(m.Length); Interlocked.Increment(ref reads); m.Span.Fill(7); return m.Length; }
        var sink = new RecordingSink();
        using var pump = new PcmPump(Read, sink, frameSamples: 1920);
        pump.Start();
        WaitFor(() => sink.Count >= 3);
        Assert.All(sink.Writes.ToArray()[..3], w => Assert.All(w, s => Assert.Equal(7, s)));
        pump.Muted = true;
        var at = sink.Count;
        var readsAt = Volatile.Read(ref reads);
        WaitFor(() => sink.Count >= at + 3);
        Assert.All(sink.Last, s => Assert.Equal(0, s));
        Assert.True(Volatile.Read(ref reads) > readsAt);
        lock (sizes) Assert.All(sizes, n => Assert.Equal(1920, n));
    }

    [Fact]
    public void Pump_stops_within_a_second_of_dispose()
    {
        var sink = new RecordingSink();
        var pump = new PcmPump(m => m.Length, sink, frameSamples: 1920);
        pump.Start();
        WaitFor(() => sink.Count >= 2);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        pump.Dispose();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
        var after = sink.Count;
        Thread.Sleep(50);
        Assert.Equal(after, sink.Count);
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Ferry.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, relative);
    }

    /// <summary>Writes the asset when FERRY_WRITE_CHECK_CLIP names the target file; otherwise does nothing.</summary>
    [Fact]
    public void Write_check_clip_when_asked()
    {
        if (Environment.GetEnvironmentVariable("FERRY_WRITE_CHECK_CLIP") is { Length: > 0 } path) CheckClip.Write(path);
    }

    [Fact]
    public void The_check_clip_decodes_on_the_pc_to_the_known_colour()
    {
        var clip = File.ReadAllBytes(RepoFile(Path.Combine("src", "Ferry.Mobile", "Assets", "check-clip.h264")));
        using var dec = new MfH264Decoder();
        DecodedFrame? last = null;
        foreach (var unit in CheckClip.Frames(clip))
            if (dec.Decode(new EncodedFrame(0, AnnexB.HasIdr(unit), unit)) is { } d) last = d;
        Assert.NotNull(last);
        Assert.Equal((CheckClip.Width, CheckClip.Height), (last!.Width, last.Height));
        var c = (CheckClip.Height / 2 * CheckClip.Width + CheckClip.Width / 2) * 4;
        Assert.InRange(last.Bgra[c], CheckClip.B - 12, CheckClip.B + 12);
        Assert.InRange(last.Bgra[c + 1], CheckClip.G - 12, CheckClip.G + 12);
        Assert.InRange(last.Bgra[c + 2], CheckClip.R - 12, CheckClip.R + 12);
    }
}
