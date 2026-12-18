using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Tests.TestUtil;

namespace Ferry.Screen.Tests;

/// <summary>Remote screen v2 on the host: the viewer-side monitor picker and per-session input control.</summary>
public class ScreenServerV2Tests
{
    private static readonly string[] Both = [ScreenProtocol.FeaturePaused, ScreenProtocol.FeatureMonitors, ScreenProtocol.FeatureControl];

    private static async Task WaitUntil(Func<bool> condition, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("condition not met");
            await Task.Delay(20);
        }
    }

    private static async Task<RawViewer> StreamAsync(ScreenHost h, string[]? features)
    {
        var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, features: features));
        return v;
    }

    /// <summary>Reads (acking frames) until the connection ends; true if it ended without a Bye.</summary>
    private static async Task<bool> ClosedAsync(RawViewer v)
    {
        try
        {
            while (true)
            {
                var m = await v.Read();
                if (m is Bye) return false;
                if (m is Frame f) try { await v.Send(new Ack(f.PtsMs)); } catch (IOException) { return true; }
            }
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or ObjectDisposedException) { return true; }
    }

    // ---- monitor picker ----

    [Fact]
    public async Task An_old_viewer_gets_no_monitor_list_and_is_closed_if_it_selects_anyway()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, [ScreenProtocol.FeaturePaused]);
        for (var i = 0; i < 3; i++) await v.NextFrameAsync(); // only frames: no MonitorList, no ControlState
        await v.Send(new SelectMonitor(1));
        Assert.True(await ClosedAsync(v));
        Assert.Single(h.Log.Starts);
    }

    [Fact]
    public async Task A_new_viewer_gets_a_list_after_the_config_and_picking_is_off_by_default()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        var list = await v.NextAsync<MonitorList>();
        Assert.False(list.CanChoose);
        Assert.Empty(list.Monitors);
        Assert.Equal(-1, list.Selected);
    }

    [Fact]
    public async Task When_allowed_the_viewer_picks_a_monitor_and_the_host_switches()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, Both);
        var list = await v.NextAsync<MonitorList>();
        Assert.True(list.CanChoose);
        Assert.Equal(["Monitor 1 — 1920×1080 (main)", "Monitor 2 — 2560×1440"], list.Monitors.Select(m => m.Name));
        Assert.True(list.Monitors[0].Primary);

        await v.Send(new SelectMonitor(1));
        Assert.Equal(1001, (await v.NextAsync<VideoConfig>()).Width); // fake source: 1000 + index
        var after = await v.NextAsync<MonitorList>();
        Assert.Equal(1, after.Selected);
        Assert.True((await v.NextFrameAsync()).Key);
        Assert.Equal([null, 1], h.Log.Starts.Select(s => s.MonitorIndex));
        Assert.Contains(h.Activity, a => a.Contains("monitor switch") && a.Contains("Monitor 2"));
    }

    [Fact]
    public async Task Choosing_is_refused_with_the_current_list_when_the_host_does_not_allow_it()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        await v.Send(new SelectMonitor(1));
        var back = await v.NextAsync<MonitorList>();
        Assert.False(back.CanChoose);
        Assert.Single(h.Log.Starts);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-2)]
    [InlineData(int.MaxValue)]
    public async Task A_monitor_that_does_not_exist_is_refused(int index)
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        await v.Send(new SelectMonitor(index));
        Assert.Equal(-1, (await v.NextAsync<MonitorList>()).Selected);
        Assert.Single(h.Log.Starts);
    }

    [Fact]
    public async Task A_second_choice_within_half_a_second_is_refused()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        await v.Send(new SelectMonitor(1));
        await v.Send(new SelectMonitor(0));
        // The switch to 1 happens; the too-fast 0 only brings a list (maybe merged into the switch's list).
        while (await v.NextNonFrameAsync() is not MonitorList { Selected: 1 }) { }
        await Task.Delay(200);
        Assert.Equal([null, 1], h.Log.Starts.Select(s => s.MonitorIndex));
    }

    [Fact]
    public async Task Picking_all_monitors_again_switches_back()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        await v.Send(new SelectMonitor(0));
        await v.NextAsync<VideoConfig>();
        await v.NextAsync<MonitorList>();
        await Task.Delay(550);
        await v.Send(new SelectMonitor(-1));
        Assert.Equal(1920, (await v.NextAsync<VideoConfig>()).Width);
        Assert.Equal(-1, (await v.NextAsync<MonitorList>()).Selected);
    }

    [Fact]
    public async Task The_host_turning_choosing_off_takes_the_picture_back_and_hides_the_picker()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        await v.Send(new SelectMonitor(1));
        await v.NextAsync<VideoConfig>();
        await v.NextAsync<MonitorList>();

        h.Server.SetViewerMayChooseMonitor(false);
        Assert.Equal(1920, (await v.NextAsync<VideoConfig>()).Width);
        var list = await v.NextAsync<MonitorList>();
        Assert.False(list.CanChoose);
        Assert.Equal(-1, list.Selected);
    }

    [Fact]
    public async Task The_host_picking_one_monitor_is_the_upper_bound()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetScope(new ScreenScope(0));
        Assert.Equal(1000, (await v.NextAsync<VideoConfig>()).Width);
        var list = await v.NextAsync<MonitorList>();
        Assert.False(list.CanChoose);
        Assert.Equal(0, list.Selected);
        await v.Send(new SelectMonitor(1));
        Assert.False((await v.NextAsync<MonitorList>()).CanChoose);
        Assert.Equal([null, 0], h.Log.Starts.Select(s => s.MonitorIndex));
    }

    [Fact]
    public async Task A_chosen_monitor_that_cannot_be_captured_falls_back_to_the_hosts_choice()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        h.Log.FailScopes[1] = true;
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        await v.Send(new SelectMonitor(1));
        Assert.Equal(1920, (await v.NextAsync<VideoConfig>()).Width);
        Assert.Equal(-1, (await v.NextAsync<MonitorList>()).Selected);
        Assert.True((await v.NextFrameAsync()).Key);
        Assert.NotNull(h.Server.Active);
        Assert.Contains(h.Activity, a => a.Contains("Monitor 2") && a.Contains("not available"));
    }

    // ---- input control ----

    [Fact]
    public async Task An_old_viewer_can_never_be_given_control()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, [ScreenProtocol.FeaturePaused]);
        await v.NextFrameAsync();
        Assert.False(h.Server.ActiveCanControl);
        Assert.False(h.Server.SetControl(true));
        for (var i = 0; i < 3; i++) await v.NextFrameAsync(); // still only frames: no ControlState
        Assert.Equal(0, h.Guard.Starts);
    }

    [Fact]
    public async Task Input_types_from_a_viewer_without_the_control_feature_close_the_connection()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, [ScreenProtocol.FeaturePaused, ScreenProtocol.FeatureMonitors]);
        await v.Send(new Key(0x41, 0, true, false));
        Assert.True(await ClosedAsync(v));
        Assert.Empty(h.Input.Calls);
    }

    [Fact]
    public async Task Input_before_the_host_allows_it_is_dropped()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        Assert.True(h.Server.ActiveCanControl);
        Assert.False(h.Server.ControlActive);
        await v.Send(new Key(0x41, 0, true, false));
        await v.Send(new Pointer(PointerAction.Down, 1, 1, MouseButton.Left, 0));
        await v.NextFrameAsync();
        await Task.Delay(100);
        Assert.Empty(h.Input.Calls);
        Assert.NotNull(h.Server.Active); // dropped, not a protocol error
    }

    [Fact]
    public async Task Allowing_control_sends_the_state_injects_input_and_logs_without_key_codes()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        var changed = 0;
        h.Server.ActiveChanged += () => Interlocked.Increment(ref changed);
        Assert.True(h.Server.SetControl(true));
        Assert.True((await v.NextAsync<ControlState>()).Allowed);
        Assert.True(h.Server.ControlActive);
        Assert.True(h.Guard.Running);
        Assert.True(changed >= 1);

        await v.Send(new Pointer(PointerAction.Move, 100, 200, MouseButton.Left, 0));
        await v.Send(new Key(0x41, 0, true, false));
        await v.Send(new Key(0x41, 0, false, false));
        await WaitUntil(() => h.Input.Calls.Count >= 4);
        Assert.Equal(["area all", "Move Left 100,200 0", "key 41 down", "key 41 up"], h.Input.Calls);
        Assert.Contains(h.Activity, a => a.Contains("control started by Laptop"));
        // Whole numbers only: the random listening port and the session id may contain the digits "41".
        Assert.DoesNotContain(h.Activity, a => System.Text.RegularExpressions.Regex.IsMatch(a, @"\b(0x)?41\b|\b65\b|100,200|\bkey\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [Fact]
    public async Task Stopping_control_lifts_held_keys_and_tells_the_viewer()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        await v.Send(new Key(0xA2, 0, true, false)); // Ctrl held
        await WaitUntil(() => h.Input.Calls.Contains("key A2 down"));

        h.Server.SetControl(false);
        var st = await v.NextAsync<ControlState>();
        Assert.False(st.Allowed);
        Assert.Equal("stopped by host", st.Reason);
        Assert.Contains("key A2 up", h.Input.Calls);
        Assert.False(h.Guard.Running);
        Assert.Contains(h.Activity, a => a.Contains("control stopped (stopped by host)"));

        await v.Send(new Key(0x42, 0, true, false)); // late input after the stop: dropped
        await v.NextFrameAsync();
        await Task.Delay(100);
        Assert.DoesNotContain("key 42 down", h.Input.Calls);
    }

    [Fact]
    public async Task A_viewer_that_vanishes_with_ctrl_held_leaves_no_stuck_key()
    {
        await using var h = await ScreenHost.StartAsync();
        var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        await v.Send(new Key(0xA2, 0, true, false));
        await WaitUntil(() => h.Input.Calls.Contains("key A2 down"));
        v.Kill();
        await WaitUntil(() => h.Input.Calls.Contains("key A2 up"));
        await WaitUntil(() => h.Server.Active == null);
        Assert.False(h.Guard.Running);
        await v.DisposeAsync();
    }

    [Fact]
    public async Task The_viewers_release_all_lifts_held_input_but_keeps_control()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        await v.Send(new Pointer(PointerAction.Down, 5, 5, MouseButton.Left, 0));
        await v.Send(new ReleaseAll());
        await WaitUntil(() => h.Input.Calls.Contains("Up Left 5,5 0"));
        Assert.True(h.Server.ControlActive);
    }

    [Fact]
    public async Task The_stop_hotkey_ends_control_at_once()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        h.Guard.PressHotkey();
        var st = await v.NextAsync<ControlState>();
        Assert.False(st.Allowed);
        Assert.Equal("stop hotkey", st.Reason);
        Assert.False(h.Server.ControlActive);
    }

    [Fact]
    public async Task A_missing_hotkey_is_logged_and_control_still_works()
    {
        await using var h = await ScreenHost.StartAsync();
        h.Guard.HotkeyAvailable = false;
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        Assert.True(h.Server.SetControl(true));
        Assert.True((await v.NextAsync<ControlState>()).Allowed);
        Assert.Contains(h.Activity, a => a.Contains("Ctrl+Alt+F12") && a.Contains("not available"));
    }

    [Fact]
    public async Task A_locked_host_screen_stops_control_and_it_cannot_be_allowed_while_paused()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        await v.NextFrameAsync();
        h.Log.Locked = true;
        h.Log.Unavailable = true;
        var seen = new List<ScreenMessage>();
        while (!seen.Any(m => m is ControlState)) seen.Add(await v.NextNonFrameAsync());
        Assert.False(seen.OfType<ControlState>().Single().Allowed);
        Assert.False(h.Server.SetControl(true));
    }

    [Fact]
    public async Task Every_new_session_starts_with_control_off()
    {
        await using var h = await ScreenHost.StartAsync();
        await using (var v = await StreamAsync(h, Both))
        {
            await v.NextAsync<MonitorList>();
            h.Server.SetControl(true);
            await v.NextAsync<ControlState>();
        }
        await WaitUntil(() => h.Server.Active == null);
        await using var again = await StreamAsync(h, Both);
        await again.NextAsync<MonitorList>(); // no ControlState(true) before it or after
        Assert.False(h.Server.ControlActive);
        await again.Send(new Key(0x41, 0, true, false));
        await again.NextFrameAsync();
        await Task.Delay(100);
        Assert.DoesNotContain("key 41 down", h.Input.Calls);
    }

    [Fact]
    public async Task The_host_users_own_mouse_pauses_the_viewers_pointer()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        h.Guard.MoveLocalMouse();
        await v.Send(new Pointer(PointerAction.Move, 7, 7, MouseButton.Left, 0));
        await v.Send(new Key(0x41, 0, true, false));
        await WaitUntil(() => h.Input.Calls.Contains("key 41 down"));
        Assert.DoesNotContain("Move Left 7,7 0", h.Input.Calls);
    }

    [Fact]
    public async Task A_monitor_switch_while_controlling_maps_input_to_the_new_monitor()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        await v.Send(new SelectMonitor(1));
        await v.NextAsync<VideoConfig>();
        await v.NextAsync<MonitorList>();
        await WaitUntil(() => h.Input.Calls.Contains("area 1"));
        Assert.True(h.Server.ControlActive);
    }

    [Fact]
    public async Task A_lagging_encoder_after_a_switch_or_mid_stream_does_not_stop_control()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        h.Log.NullAfterRestart = 2; // a fresh hardware encoder gives nothing for a frame or two
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        await v.Send(new SelectMonitor(1));
        await v.NextAsync<VideoConfig>();
        await v.NextAsync<MonitorList>();
        await v.NextFrameAsync(); // pictures flow again on the new monitor
        Interlocked.Exchange(ref h.Log.Hiccups, 2); // and one more hiccup mid-stream
        await Task.Delay(150);
        await v.NextFrameAsync();
        Assert.True(h.Server.ControlActive);
        Assert.DoesNotContain(h.Activity, a => a.Contains("control stopped"));
    }

    [Fact]
    public async Task Stop_sharing_lifts_held_input_before_it_returns()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        h.Server.SetControl(true);
        await v.NextAsync<ControlState>();
        await v.Send(new Key(0xA0, 0, true, false)); // Shift held
        await v.Send(new Pointer(PointerAction.Down, 10, 10, MouseButton.Left, 0)); // dragging
        await WaitUntil(() => h.Input.Calls.Contains("Down Left 10,10 0"));

        h.Server.StopSharing();
        Assert.Contains("key A0 up", h.Input.Calls); // at once, not when the session task unwinds
        Assert.Contains(h.Input.Calls, c => c.StartsWith("Up Left"));
        Assert.False(h.Server.ControlActive);
        Assert.False(h.Server.SetControl(true)); // and it can't be switched back on for the ending session
    }

    [Fact]
    public async Task Spammed_monitor_picks_do_not_list_the_monitors_every_time()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var v = await StreamAsync(h, Both);
        await v.NextAsync<MonitorList>();
        var before = h.MonitorCalls;
        for (var i = 0; i < 40; i++) await v.Send(new SelectMonitor(i % 2 == 0 ? 7 : 1));
        await Task.Delay(300);
        Assert.True(h.MonitorCalls - before < 12, $"listed {h.MonitorCalls - before} times");
    }
}
