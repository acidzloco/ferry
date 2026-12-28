using Ferry.Screen.Viewer;

namespace Ferry.Screen.Tests;

/// <summary>All times are plain numbers (ms on a simulated local clock): nothing here sleeps or reads the wall clock.</summary>
public class AvSyncTests
{
    /// <summary>A stream whose video arrives 10 ms after its pts and is shown <paramref name="lag"/> ms later.</summary>
    private static AvSync WithVideoLag(long lag)
    {
        var s = new AvSync();
        for (long pts = 0; pts <= 1000; pts += 33)
        {
            s.VideoArrived(pts, pts + 10);
            s.VideoShown(pts, pts + 10 + lag);
        }
        return s;
    }

    [Fact]
    public void A_sound_block_sent_after_it_played_still_lines_up_with_its_picture()
    {
        var s = new AvSync();
        s.VideoArrived(1000, 5000); // picture pts 1000 arrives at 5000 and shows at once
        s.VideoShown(1000, 5000);
        // Its sound can only be sent once it has played: it arrives 20 ms after the picture of the same moment.
        var at = s.PlayAt(1000, 5020);
        Assert.Equal(5000 + s.MarginMs, at); // the picture's time + margin, not the late arrival + margin
        Assert.Equal(5300, s.PlayAt(1020, 5300)); // a packet far later than its slot plays when it arrives, never before
    }

    /// <summary>A Mate 20 on 26 Dec: the picture's age swung with its frame rate, and the sound jumped back and forth with it.</summary>
    [Fact]
    public void A_picture_that_wobbles_does_not_make_the_sound_jump_back_and_forth()
    {
        var s = new AvSync();
        var moves = 0;
        for (long t = 0; t < 30_000; t += 20)
        {
            if (t % 40 == 0)
            {
                s.VideoArrived(t, t + 10);
                s.VideoShown(t, t + 10 + (t / 800 % 2 == 0 ? 120 : 200)); // 0.8 s quick, 0.8 s slow
            }
            s.PlayAt(t, t + 12);
            if (s.AnchorMovedMs != 0) moves++;
        }
        Assert.InRange(moves, 0, 10); // it was one for every swing or more
    }

    [Fact]
    public void Video_lag_0_gives_60_to_100_ms_delay()
    {
        var d = WithVideoLag(0).DelayFor(1000, 1010);
        Assert.InRange(d, AvSync.MarginMinMs, AvSync.MarginMaxMs);
    }

    [Fact]
    public void Video_lag_200_gives_about_260_ms()
    {
        var s = WithVideoLag(200);
        Assert.InRange(s.DelayFor(1000, 1010), 255, 265);
        Assert.InRange(s.OffsetMs, 55, 65); // sound slightly behind the picture: the jitter margin
        Assert.False(s.OverCap);
    }

    [Fact]
    public void Video_lag_800_is_capped_at_400()
    {
        var s = WithVideoLag(800);
        Assert.Equal(AvSync.MaxDelayMs, s.DelayFor(1000, 1010));
        Assert.True(s.OverCap);
        Assert.Equal(-400, s.OffsetMs); // sound ahead of a very late picture (400 - 800), reported
    }

    [Fact]
    public void Dropped_video_frames_do_not_let_sound_run_ahead()
    {
        var s = WithVideoLag(0); // last frame shown: pts 990
        var before = s.DelayFor(1000, 1010);
        var stalled = s.DelayFor(1300, 1310); // picture stuck at 990 for 300 ms
        var longer = s.DelayFor(1700, 1710);
        Assert.True(stalled > before + 100, $"{before} -> {stalled}");
        Assert.True(longer >= stalled);
        Assert.Equal(AvSync.MaxDelayMs, longer); // but never more than the cap
    }

    [Fact]
    public void Offset_stays_in_lip_sync_range_in_normal_operation()
    {
        var rnd = new Random(42);
        var s = new AvSync();
        const long net = 30;
        double videoDelay = 0; // smoothed picture delay as a viewer perceives it
        var nextVideo = 0L;
        var worst = (Min: long.MaxValue, Max: long.MinValue);
        for (long pts = 0; pts < 10_000; pts += 20)
        {
            var lag = (long)(100 + 100 * Math.Sin(pts / 1500.0)); // picture lag drifting 0..200 ms (busy link)
            while (nextVideo <= pts)
            {
                var arrival = nextVideo + net + rnd.Next(-15, 16);
                var shown = arrival + lag;
                s.VideoArrived(nextVideo, arrival);
                s.VideoShown(nextVideo, shown);
                videoDelay = videoDelay == 0 ? shown - nextVideo : videoDelay + 0.1 * (shown - nextVideo - videoDelay);
                nextVideo += 33;
            }
            var playAt = s.PlayAt(pts, pts + net + rnd.Next(-15, 16));
            if (pts < 1000) continue; // settling
            var offset = (long)Math.Round(playAt - pts - videoDelay);
            worst = (Math.Min(worst.Min, offset), Math.Max(worst.Max, offset));
        }
        Assert.True(worst.Min >= -45 && worst.Max <= 125, $"offset {worst.Min}..{worst.Max} ms");
    }

    [Fact]
    public void Reset_reanchors()
    {
        var s = WithVideoLag(0);
        var first = s.PlayAt(1000, 1010);
        s.Reset();
        for (long pts = 5000; pts <= 6000; pts += 33) { s.VideoArrived(pts, pts + 10); s.VideoShown(pts, pts + 210); }
        var after = s.PlayAt(6000, 6010);
        Assert.Equal(1010 + 60, first);
        Assert.Equal(6010 + 260, after); // new picture lag, new anchor
    }

    [Fact]
    public void A_pts_gap_reanchors_on_the_next_packet()
    {
        var s = WithVideoLag(0);
        Assert.Equal(1070, s.PlayAt(1000, 1010));
        for (long pts = 1023; pts <= 31_000; pts += 33) { s.VideoArrived(pts, pts + 10); s.VideoShown(pts, pts + 10); } // picture goes on
        // 30 s of silence: the next packet's pts jumps far ahead; it plays margin after it arrives, not later
        Assert.Equal(31_010 + 60, s.PlayAt(31_000, 31_010));
    }

    [Fact]
    public void Underruns_widen_the_margin_up_to_100_and_it_shrinks_back()
    {
        var s = WithVideoLag(0);
        s.Underrun(1000);
        Assert.Equal(80, s.MarginMs);
        s.Underrun(1100); s.Underrun(1200);
        Assert.Equal(AvSync.MarginMaxMs, s.MarginMs);
        s.DelayFor(11_300, 11_310); // 10 s without an underrun
        Assert.Equal(90, s.MarginMs);
    }
}
