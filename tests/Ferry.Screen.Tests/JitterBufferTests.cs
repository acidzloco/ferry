using Ferry.Screen.Protocol;
using Ferry.Screen.Sound;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Screen.Tests;

public class JitterBufferTests
{
    private const int Frame = AudioFormat.FrameSamples * AudioFormat.Channels;

    /// <summary>A frame whose every sample is <paramref name="mark"/> (identifies it in the output).</summary>
    private static short[] Mark(short mark) => Enumerable.Repeat(mark, Frame).ToArray();

    /// <summary>Reads <paramref name="ms"/> of output in 20 ms blocks from <paramref name="now"/>; one mark per block.</summary>
    private static List<short> Play(JitterBuffer b, long now, int ms, Func<short[]?>? conceal = null)
    {
        var marks = new List<short>();
        var block = new short[Frame];
        for (var t = 0; t < ms; t += 20)
        {
            b.Read(block, now + t, conceal);
            marks.Add(block[Frame / 2]);
        }
        return marks;
    }

    [Fact]
    public void Reordered_packets_play_in_pts_order()
    {
        var b = new JitterBuffer();
        b.Add(40, Mark(3), 140);
        b.Add(0, Mark(1), 100);
        b.Add(20, Mark(2), 120);
        Assert.Equal([1, 2, 3], Play(b, 100, 60));
    }

    [Fact]
    public void Moving_the_queue_earlier_skips_what_is_now_late()
    {
        var b = new JitterBuffer();
        for (short i = 0; i < 5; i++) b.Add(i * 20, Mark((short)(i + 1)), 100 + i * 20); // 1..5 due at 100..180
        b.Shift(-40); // the picture got 40 ms quicker: sound follows at once
        Assert.Equal([3, 4, 5], Play(b, 100, 60)); // 1 and 2 are skipped, not played late
    }

    [Fact]
    public void A_planned_gap_is_not_an_underrun()
    {
        var b = new JitterBuffer();
        b.Add(0, Mark(1), 100);
        b.Add(20, Mark(2), 160); // re-anchored 40 ms later: the packet is here, just not due yet
        Play(b, 100, 80, () => Mark(9));
        Assert.False(b.TakeUnderrun()); // nothing was missing: the jitter margin must not grow
        b.Add(40, Mark(3), 180);
        Play(b, 180, 20);
        Play(b, 200, 40, () => Mark(9)); // now nothing arrived in time
        Assert.True(b.TakeUnderrun());
    }

    [Fact]
    public void Picture_getting_quicker_brings_queued_sound_forward()
    {
        var s = new AvSync();
        s.VideoArrived(0, 1000);
        s.VideoShown(0, 1150); // picture 150 ms late
        var first = s.PlayAt(0, 1000);
        Assert.Equal(0, s.AnchorMovedMs);
        for (var i = 0; i < 60; i++) s.VideoShown(20 * i, 1000 + 20 * i); // now shown at once
        s.PlayAt(20, 1020);
        Assert.True(s.AnchorMovedMs < -25, $"anchor moved {s.AnchorMovedMs} ms (from {first})");
    }

    [Fact]
    public void Late_packet_is_dropped()
    {
        var b = new JitterBuffer();
        b.Add(0, Mark(1), 100);
        Assert.Equal([0], Play(b, 200, 20));
        Assert.Equal(1, b.Late);
    }

    [Fact]
    public void Overflow_trims_to_target()
    {
        var b = new JitterBuffer();
        for (var i = 0; i < 30; i++) b.Add(i * 20, Mark((short)(i + 1)), 100 + i * 20);
        Assert.Equal(600, b.QueuedMs(100));
        var shift = b.Trim(100, targetMs: 80);
        Assert.True(b.QueuedMs(100) <= 80);
        Assert.Equal(26, b.Dropped);
        Assert.Equal(520, shift);
        Assert.Equal([27, 28, 29, 30], Play(b, 100, 80)); // the newest, due now: latency came down
    }

    [Fact]
    public void Underrun_conceals_three_frames_then_silence()
    {
        var b = new JitterBuffer();
        b.Add(0, Mark(1), 100);
        b.Add(20, Mark(2), 120);
        var marks = Play(b, 100, 160, () => Mark(7));
        Assert.Equal([1, 2, 7, 7, 7, 0, 0, 0], marks);
        Assert.Equal(3, b.Concealed);
        Assert.True(b.TakeUnderrun());
        Assert.False(b.TakeUnderrun());
    }
}

/// <summary>Whole viewer sound path (Opus decode + sync + buffer) on a fake clock.</summary>
public class ScreenAudioTests
{
    private const int Frame = AudioFormat.FrameSamples * AudioFormat.Channels;

    private static IEnumerable<Audio> Packets(long fromPts, int count)
    {
        var enc = new OpusFrameEncoder();
        var buf = new byte[AudioFormat.MaxPacket];
        for (var i = 0; i < count; i++)
        {
            var n = enc.Encode(OpusFrameCodecTests.Tone((int)(fromPts / 20) + i), buf);
            yield return new Audio(fromPts + i * 20, buf.AsSpan(0, n).ToArray());
        }
    }

    private static bool Loud(short[] block) => block.Any(v => Math.Abs((int)v) > 200);

    /// <summary>
    /// Viewer-time simulation on the fake clock: the host's clock runs <paramref name="ppm"/> off the viewer's; a
    /// picture every 20 ms (host time) arrives at once and shows 5 ms later; each 20 ms sound block leaves the host once
    /// it has played and arrives <paramref name="soundPathMs"/> later; the output pulls 20 ms with a 40 ms device
    /// latency, like WasapiAudioOutput. Returns the share of audible blocks in the last 30 s and the worst A/V offset
    /// (sound behind its picture, ms) and over-cap flag seen in that time.
    /// </summary>
    private static (double Audible, int WorstOffset, bool OverCap) AudibleAtTheEnd(int minutes, double ppm, int soundPathMs)
    {
        var clock = new FakeTimeProvider();
        var a = new ScreenAudio(clock) { OutputLatencyMs = 40 };
        a.OnState(new AudioState(true));
        var tone = Packets(0, 1).Single().Data;
        var block = new short[Frame];
        var inFlight = new Queue<(long Arrive, long Pts)>();
        long nextVideo = 0, nextSound = 0;
        int heard = 0, blocks = 0, worst = 0;
        var overCap = false;
        var steps = minutes * 60_000 / 20;
        for (var step = 0; step < steps; step++)
        {
            var now = a.Now;
            var host = (long)(now * (1 + ppm * 1e-6));
            for (; nextVideo <= host; nextVideo += 20)
            {
                a.OnVideoArrived(nextVideo, now);
                a.OnVideoShown(nextVideo, now + 5);
            }
            for (; nextSound + 20 <= host; nextSound += 20) inFlight.Enqueue((now + soundPathMs, nextSound));
            while (inFlight.Count > 0 && inFlight.Peek().Arrive <= now) a.OnAudio(new Audio(inFlight.Dequeue().Pts, tone), now);
            a.Read(block);
            if (step >= steps - 1500)
            {
                blocks++;
                if (Loud(block)) heard++;
                if (Math.Abs(a.OffsetMs) > Math.Abs(worst)) worst = a.OffsetMs;
                overCap |= a.OverCap;
            }
            clock.Advance(TimeSpan.FromMilliseconds(20));
        }
        return ((double)heard / blocks, worst, overCap);
    }

    [Fact]
    public void Host_clock_running_slow_keeps_the_sound_playing()
    {
        // 1000 ppm for 12 min = the drift 100 ppm (ordinary between two PCs) builds up in 2 h.
        var (audible, worst, overCap) = AudibleAtTheEnd(12, -1000, 30);
        Assert.True(audible > 0.95, $"{audible:P0} audible");
        Assert.InRange(worst, -45, 125); // still in step with the picture
        Assert.False(overCap);
    }

    [Fact]
    public void Host_clock_running_fast_keeps_the_sound_playing()
    {
        var (audible, worst, overCap) = AudibleAtTheEnd(12, 1000, 30);
        Assert.True(audible > 0.95, $"{audible:P0} audible");
        Assert.InRange(worst, -45, 125);
        Assert.False(overCap);
    }

    [Fact]
    public void Sound_path_slower_than_the_picture_still_plays()
    {
        var (audible, worst, _) = AudibleAtTheEnd(1, 0, 70);
        Assert.True(audible > 0.95, $"{audible:P0} audible"); // late against its picture, but heard
        Assert.InRange(worst, 100, 200); // and the readout says how late
    }

    [Fact]
    public void Long_silence_then_sound_restarts_within_the_buffer_window()
    {
        var clock = new FakeTimeProvider();
        var a = new ScreenAudio(clock);
        a.OnState(new AudioState(true));
        long Now() => a.Now;
        var block = new short[Frame];
        foreach (var p in Packets(0, 10)) { a.OnAudio(p, Now()); a.Read(block); clock.Advance(TimeSpan.FromMilliseconds(20)); }
        for (var i = 0; i < 1500; i++) { a.Read(block); clock.Advance(TimeSpan.FromMilliseconds(20)); } // 30 s, nothing sent
        var arrived = Now();
        var queue = new Queue<Audio>(Packets(30_200, 20));
        long? firstSound = null;
        while (queue.Count > 0 || firstSound == null)
        {
            if (queue.Count > 0) a.OnAudio(queue.Dequeue(), Now());
            a.Read(block);
            if (firstSound == null && Loud(block)) firstSound = Now();
            clock.Advance(TimeSpan.FromMilliseconds(20));
            Assert.True(Now() - arrived < 1000, "sound never came back");
        }
        Assert.True(firstSound - arrived <= 100, $"{firstSound - arrived} ms after it arrived");
        Assert.Equal(0, a.Late);
    }

    [Fact]
    public void Clock_drift_one_percent_stays_bounded()
    {
        var clock = new FakeTimeProvider();
        var a = new ScreenAudio(clock);
        a.OnState(new AudioState(true));
        long Now() => a.Now;
        var block = new short[Frame];
        var max = 0;
        var i = 0;
        foreach (var p in Packets(0, 3000)) // 60 s of host time, sent 1 % faster than real time
        {
            a.OnAudio(p, Now());
            if (i++ % 101 != 0) { a.Read(block); clock.Advance(TimeSpan.FromMilliseconds(20)); } // host 101 frames per 100 read
            max = Math.Max(max, a.QueuedMs);
        }
        Assert.True(max <= 200, $"queued up to {max} ms");
    }

    [Fact]
    public void Unknown_codec_stays_silent()
    {
        var clock = new FakeTimeProvider();
        var a = new ScreenAudio(clock);
        a.OnState(new AudioState(true, Codec: "flac"));
        foreach (var p in Packets(0, 10)) a.OnAudio(p, 0);
        var block = new short[Frame];
        for (var i = 0; i < 10; i++) { a.Read(block); clock.Advance(TimeSpan.FromMilliseconds(20)); Assert.False(Loud(block)); }
        Assert.False(a.Playing);
    }
}
