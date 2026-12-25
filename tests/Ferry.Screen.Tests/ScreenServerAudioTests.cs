using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Screen.Tests;

/// <summary>Host side of sound. Fake sources only; assertions are about order and counts, never about elapsed time.</summary>
public class ScreenServerAudioTests
{
    private static readonly string[] AudioViewer = [ScreenProtocol.FeaturePaused, ScreenProtocol.FeatureAudio];
    private static readonly string[] OldViewer = [ScreenProtocol.FeaturePaused];

    private static async Task<RawViewer> Viewer(ScreenHost h, string[] features)
    {
        var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, features: features));
        return v;
    }

    /// <summary>Reads (acking frames) until <paramref name="done"/> says so, or <paramref name="max"/> messages.</summary>
    private static async Task<List<ScreenMessage>> Collect(RawViewer v, Func<List<ScreenMessage>, bool> done, int max = 400)
    {
        var list = new List<ScreenMessage>();
        while (list.Count < max && !done(list))
        {
            var m = await v.Read();
            if (m is Frame f) await v.Send(new Ack(f.PtsMs));
            if (m is Bye b) throw new IOException("bye: " + b.Reason);
            list.Add(m);
        }
        return list;
    }

    /// <summary>Reads for a fixed number of video frames (or until the read times out when nothing comes).</summary>
    private static Task<List<ScreenMessage>> Frames(RawViewer v, int frames) => Collect(v, l => l.Count(m => m is Frame) >= frames);

    private static async Task<List<ScreenMessage>> Quiet(RawViewer v, int ms)
    {
        var list = new List<ScreenMessage>();
        var until = Environment.TickCount64 + ms;
        try
        {
            while (true)
            {
                var m = await v.Read(TimeSpan.FromMilliseconds(Math.Max(0, until - Environment.TickCount64)));
                if (m is Frame f) await v.Send(new Ack(f.PtsMs));
                list.Add(m);
            }
        }
        catch (TimeoutException) { }
        return list;
    }

    private static async Task WaitUntil(Func<bool> condition, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("condition not met");
            await Task.Delay(20);
        }
    }

    private static bool IsSound(ScreenMessage m) => m is AudioState or Audio;

    [Fact]
    public async Task Switch_off_sends_no_sound_and_never_starts_the_source()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await Viewer(h, AudioViewer);
        var seen = await Frames(v, 30);
        Assert.DoesNotContain(seen, IsSound);
        Assert.Equal(0, h.AudioLog.Starts);
        Assert.False(h.Server.ActiveHasSound);
    }

    [Fact]
    public async Task Viewer_without_the_audio_feature_gets_no_sound()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var v = await Viewer(h, OldViewer);
        var seen = await Frames(v, 30);
        Assert.DoesNotContain(seen, IsSound);
        Assert.Equal(0, h.AudioLog.Starts);
        Assert.False(h.Server.ActiveHasSound);
    }

    [Fact]
    public async Task A_host_from_before_sound_never_sends_it()
    {
        await using var h = await ScreenHost.StartAsync(o => { o.ShareSound = true; o.SendAudio = false; });
        await using var v = await Viewer(h, AudioViewer);
        Assert.DoesNotContain(await Frames(v, 20), IsSound);
    }

    [Fact]
    public async Task Sound_starts_after_the_first_frame_with_state_then_packets()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var v = await Viewer(h, AudioViewer);
        var seen = await Collect(v, l => l.Count(m => m is Audio) >= 3);
        var firstFrame = seen.FindIndex(m => m is Frame);
        var state = seen.FindIndex(m => m is AudioState);
        Assert.True(firstFrame >= 0 && state > firstFrame, "AudioState only after the first frame");
        Assert.Equal(new AudioState(true), seen[state]);
        Assert.True(seen.FindIndex(m => m is Audio) > state);
        Assert.True(h.Server.ActiveHasSound);
        Assert.Contains(h.Activity, a => a.Contains("sound on for Laptop"));
    }

    [Fact]
    public async Task Locked_at_connect_sends_no_sound_until_unlocked()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        h.Log.Locked = true;
        h.Log.Unavailable = true;
        await using var v = await Viewer(h, AudioViewer);
        Assert.DoesNotContain(await Quiet(v, 400), IsSound);
        Assert.Equal(0, h.AudioLog.Starts);
        h.Log.Locked = false;
        h.Log.Unavailable = false;
        var seen = await Collect(v, l => l.Any(m => m is AudioState));
        Assert.Equal(new AudioState(true), seen.Last());
    }

    [Fact]
    public async Task Lock_stops_the_capture_and_unlock_restarts_it()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var v = await Viewer(h, AudioViewer);
        await Collect(v, l => l.Any(m => m is Audio));
        h.Log.Locked = true;
        h.Log.Unavailable = true;
        var seen = await Collect(v, l => l.Contains(new AudioState(false)));
        Assert.Equal(new AudioState(false), seen.Last());
        await WaitUntil(() => h.AudioLog.Stops == 1);
        h.Log.Locked = false;
        h.Log.Unavailable = false;
        seen = await Collect(v, l => l.Contains(new AudioState(true)));
        Assert.Equal(2, h.AudioLog.Starts);
    }

    [Fact]
    public async Task After_a_pause_sound_waits_for_the_first_new_frame()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var v = await Viewer(h, AudioViewer);
        await Collect(v, l => l.Any(m => m is Audio));
        h.Log.Locked = true;
        h.Log.Unavailable = true;
        await Collect(v, l => l.Contains(new AudioState(false)));
        h.Log.Locked = false; // unlocked, but the picture isn't back yet
        Assert.DoesNotContain(await Quiet(v, 400), m => m is AudioState);
        Assert.Equal(1, h.AudioLog.Starts);
        h.Log.Unavailable = false;
        var seen = await Collect(v, l => l.Contains(new AudioState(true)));
        Assert.True(seen.FindIndex(m => m is Frame) < seen.IndexOf(new AudioState(true)), "a frame goes out first");
    }

    [Fact]
    public async Task A_missing_frame_or_two_does_not_stop_sound()
    {
        // The encoder can return no frame when the GPU is busy (a game running): not a pause.
        var clock = new FakeTimeProvider();
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true, clock);
        await using var v = await Viewer(h, AudioViewer);
        await Collect(v, l => l.Any(m => m is Audio));
        h.Log.Unavailable = true; // no frames, the desktop is showing, and less than the grace passes on the clock
        clock.Advance(ScreenServer.SoundPauseGrace - TimeSpan.FromMilliseconds(50));
        var during = await Quiet(v, 300);
        h.Log.Unavailable = false;
        var after = await Frames(v, 5);
        Assert.DoesNotContain(during.Concat(after), m => m is AudioState);
        Assert.Equal(0, h.AudioLog.Stops);
    }

    [Fact]
    public async Task A_missing_frame_or_two_is_not_shown_as_a_locked_screen()
    {
        var clock = new FakeTimeProvider();
        await using var h = await ScreenHost.StartAsync(null, clock);
        await using var v = await Viewer(h, OldViewer);
        await Frames(v, 3);
        h.Log.Unavailable = true;
        clock.Advance(ScreenServer.SoundPauseGrace - TimeSpan.FromMilliseconds(50));
        var during = await Quiet(v, 300);
        h.Log.Unavailable = false;
        var after = await Frames(v, 5);
        Assert.DoesNotContain(during.Concat(after), m => m is Paused);
        Assert.DoesNotContain(h.Activity, a => a.Contains("picture paused"));
    }

    [Fact]
    public async Task A_viewer_who_joins_a_running_capture_gets_picture_and_sound_on_one_timeline()
    {
        var clock = new FakeTimeProvider();
        await using var h = await ScreenHost.StartAsync(o => { o.ShareSound = true; o.MaxConcurrentViewers = 2; }, clock);
        h.Log.Clock = clock;
        h.AudioLog.Clock = clock;
        await using var first = await Viewer(h, AudioViewer);
        await Frames(first, 3);
        using var stop = new CancellationTokenSource();
        var watching = Task.Run(async () => { while (!stop.IsCancellationRequested) await Frames(first, 1); });
        clock.Advance(TimeSpan.FromSeconds(20)); // the capture is 20 s old when the second one joins
        await using var second = await Viewer(h, AudioViewer);
        var seen = await Collect(second, l => l.Any(m => m is Frame) && l.Count(m => m is Audio) >= 3);
        stop.Cancel();
        await watching;
        var video = ((Frame)seen.Last(m => m is Frame)).PtsMs;
        var audio = ((Audio)seen.Last(m => m is Audio)).PtsMs;
        Assert.True(Math.Abs(video - audio) <= 200, $"video {video} audio {audio}");
    }

    [Fact]
    public async Task A_short_picture_pause_without_a_lock_still_stops_sound_and_logs_it()
    {
        // Capture lost for a moment (display mode change, a fullscreen app): once the picture is gone for the grace,
        // sound pauses too, and comes back with the first new frame.
        var clock = new FakeTimeProvider();
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true, clock);
        await using var v = await Viewer(h, AudioViewer);
        await Collect(v, l => l.Any(m => m is Audio));
        h.Log.Unavailable = true; // no picture, desktop not locked
        await Quiet(v, 100); // the loop sees the missing picture
        clock.Advance(ScreenServer.SoundPauseGrace + TimeSpan.FromMilliseconds(50));
        await Collect(v, l => l.Contains(new AudioState(false)));
        Assert.Contains(h.Activity, a => a.Contains("picture paused"));
        Assert.Contains(h.Activity, a => a.Contains("sound off"));
        h.Log.Unavailable = false;
        var seen = await Collect(v, l => l.Contains(new AudioState(true)));
        Assert.True(seen.FindIndex(m => m is Frame) < seen.IndexOf(new AudioState(true)), "a frame goes out first");
        Assert.Equal(2, h.AudioLog.Starts);
    }

    [Fact]
    public async Task Toggle_mid_session()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await Viewer(h, AudioViewer);
        Assert.DoesNotContain(await Frames(v, 5), IsSound);
        h.Options.ShareSound = true;
        var on = await Collect(v, l => l.Count(m => m is Audio) >= 2);
        Assert.Contains(new AudioState(true), on);
        h.Options.ShareSound = false;
        await Collect(v, l => l.Contains(new AudioState(false)));
        await WaitUntil(() => h.AudioLog.Stops == 1);
        Assert.DoesNotContain(await Frames(v, 15), IsSound);
        Assert.Contains(h.Activity, a => a.Contains("sound off for Laptop"));
    }

    [Fact]
    public async Task Audio_and_video_share_one_timeline_across_a_monitor_switch()
    {
        var clock = new FakeTimeProvider();
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true, clock);
        h.Log.Clock = clock;
        h.AudioLog.Clock = clock;
        h.Log.RestartDelay = TimeSpan.FromMilliseconds(300);
        await using var v = await Viewer(h, AudioViewer);
        await Collect(v, l => l.Count(m => m is Audio) >= 2);
        h.Server.SetScope(new ScreenScope(1));
        var seen = await Collect(v, l =>
        {
            var cfg = l.FindIndex(m => m is VideoConfig);
            return cfg >= 0 && l.Skip(cfg).Any(m => m is Frame) && l.Skip(cfg).Count(m => m is Audio) >= 3;
        });
        var cfgAt = seen.FindIndex(m => m is VideoConfig);
        var video = ((Frame)seen.Skip(cfgAt).First(m => m is Frame)).PtsMs;
        var audio = ((Audio)seen.Skip(cfgAt).Last(m => m is Audio)).PtsMs;
        Assert.True(Math.Abs(video - audio) <= 40, $"video {video} audio {audio}");
    }

    [Fact]
    public async Task Device_change_is_logged_without_a_new_state()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var v = await Viewer(h, AudioViewer);
        await Collect(v, l => l.Any(m => m is Audio));
        h.AudioLog.Current!.RaiseDeviceChanged("Headphones");
        var seen = await Collect(v, l => l.Count(m => m is Audio) >= 10);
        Assert.DoesNotContain(seen, m => m is AudioState);
        var pts = seen.OfType<Audio>().Select(a => a.PtsMs).ToList();
        Assert.Equal(pts.Order(), pts);
        Assert.Contains(h.Activity, a => a.Contains("sound device changed"));
        Assert.Equal(1, h.AudioLog.Starts);
    }

    [Fact]
    public async Task No_output_device_keeps_the_picture()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        h.AudioLog.UnavailableReason = "no output device";
        await using var v = await Viewer(h, AudioViewer);
        var seen = await Frames(v, 30);
        Assert.DoesNotContain(seen, IsSound);
        Assert.False(h.Server.ActiveHasSound);
        Assert.Equal(1, h.AudioLog.Starts); // tried once, not on every frame
    }

    [Fact]
    public async Task Sound_that_cannot_even_be_created_keeps_the_picture()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        h.AudioLog.CreateFails = true;
        await using var v = await Viewer(h, AudioViewer);
        var seen = await Frames(v, 30);
        Assert.DoesNotContain(seen, IsSound);
        Assert.Single(h.Activity, a => a.Contains("sound unavailable"));
    }

    [Fact]
    public async Task Switching_sound_off_and_on_tries_again_after_it_was_unavailable()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        h.AudioLog.UnavailableReason = "no output device";
        await using var v = await Viewer(h, AudioViewer);
        Assert.DoesNotContain(await Frames(v, 10), IsSound);
        h.AudioLog.UnavailableReason = null; // headphones plugged back in
        h.Options.ShareSound = false;
        await Frames(v, 5);
        h.Options.ShareSound = true;
        await Collect(v, l => l.Any(m => m is Audio));
        Assert.Equal(2, h.AudioLog.Starts);
    }

    [Fact]
    public async Task No_output_device_is_logged_once()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var v = await Viewer(h, AudioViewer);
        await Collect(v, l => l.Any(m => m is Audio));
        var src = h.AudioLog.Current!;
        src.RaiseUnavailable("no output device");
        await Collect(v, l => l.Contains(new AudioState(false)));
        src.RaiseUnavailable("no output device");
        src.RaiseUnavailable("no output device");
        Assert.DoesNotContain(await Frames(v, 10), IsSound);
        Assert.Single(h.Activity, a => a.Contains("sound unavailable: no output device"));
    }

    [Fact]
    public async Task Old_viewer_is_asked_about_without_sound()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using (var old = await Viewer(h, OldViewer)) { }
        await WaitUntil(() => h.Server.Active == null);
        await using var v = await Viewer(h, AudioViewer);
        Assert.Equal([false, true], h.Approver.WithSound.ToArray());
    }

    [Fact]
    public async Task A_lock_stops_sound_even_while_the_video_loop_is_stuck()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var v = await Viewer(h, AudioViewer);
        Assert.Contains(await Collect(v, l => l.Count(m => m is Audio) >= 3), m => m is Audio);
        h.Log.Stall = true; // the video loop hangs in capture (a slow viewer's send never ends)
        await Task.Delay(100);
        h.Log.Locked = true; // the host screen locks while the loop cannot look
        await Quiet(v, 120); // whatever was already in flight
        Assert.DoesNotContain(await Quiet(v, 400), m => m is Audio); // no sound after the lock, loop stuck or not
        // Unlocked and the picture comes back: sound starts again.
        h.Log.Locked = false;
        h.Log.Unavailable = false;
        h.Log.Stall = false;
        Assert.Contains(await Collect(v, l => l.Count(m => m is Audio) >= 3), m => m is Audio);
    }

    [Fact]
    public async Task Switching_sound_off_stops_it_even_while_the_video_loop_is_stuck()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var v = await Viewer(h, AudioViewer);
        Assert.Contains(await Collect(v, l => l.Count(m => m is Audio) >= 3), m => m is Audio);
        h.Log.Stall = true;
        await Task.Delay(100);
        h.Options.ShareSound = false; // the owner's switch, with the loop busy
        await Quiet(v, 120);
        Assert.DoesNotContain(await Quiet(v, 400), m => m is Audio);
        h.Options.ShareSound = true;
        h.Log.Stall = false;
        Assert.Contains(await Collect(v, l => l.Count(m => m is Audio) >= 3), m => m is Audio);
    }
}
