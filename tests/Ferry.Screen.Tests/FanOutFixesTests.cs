using System.Net;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Windows.Capture;
using Ferry.Screen.Windows.Input;

namespace Ferry.Screen.Tests;

public class FanOutFixesTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private sealed class Src(int failAfter = int.MaxValue, Action? onKey = null, Action? onStop = null) : IScreenSource
    {
        private int _n;
        private volatile bool _key = true;
        public VideoConfig Start(ScreenScope scope, int maxBitrate) => new("h264", 1280, 720, 30, maxBitrate);
        public async ValueTask<EncodedFrame?> NextAsync(CancellationToken ct)
        {
            await Task.Delay(5, ct);
            if (_n >= failAfter) throw new InvalidOperationException("encoder died");
            var i = _n++;
            var key = _key;
            _key = false;
            return new EncodedFrame(i, key, new byte[] { 0, 0, 0, 1, 0x41 });
        }
        public void RequestKeyframe() { _key = true; onKey?.Invoke(); }
        public void SetBitrate(int bps) { }
        public void Stop() => onStop?.Invoke();
    }

    private sealed class Guard : IHostInputGuard
    {
        public volatile bool Running;
        public bool Start() { Running = true; return true; }   // same rule as HostInputGuard: one watcher, not counted
        public void Stop() => Running = false;
        public event Action? StopRequested { add { } remove { } }
        public event Action? LocalMouse { add { } remove { } }
    }

    private sealed class Injector : IInputInjector
    {
        public void SetArea(ScreenScope scope) { }
        public void Pointer(PointerAction action, int x, int y, MouseButton button, int delta) { }
        public void Key(int vk, int scan, bool down, bool extended) { }
    }

    [Fact]
    public async Task Slow_viewer_never_gets_a_delta_frame_after_a_gap()
    {
        var pool = new SharedSourcePool(() => new Src());
        using var fast = pool.Subscribe(ScreenScope.AllMonitors, 1_000_000);
        using var slow = pool.Subscribe(ScreenScope.AllMonitors, 1_000_000);
        for (var i = 0; i < 20; i++) await fast.NextAsync(CancellationToken.None);
        long last = -1;
        for (var i = 0; i < 2; i++)
        {
            var f = (await slow.NextAsync(CancellationToken.None)).Frame!;
            Assert.True(f.Key || f.PtsMs == last + 1, $"delta frame {f.PtsMs} delivered after {last}: its reference frames were dropped");
            last = f.PtsMs;
        }
    }

    [Fact]
    public async Task A_viewer_that_fell_behind_gets_a_keyframe_when_it_catches_up()
    {
        var asked = 0;
        var pool = new SharedSourcePool(() => new Src(onKey: () => Interlocked.Increment(ref asked)));
        using var fast = pool.Subscribe(ScreenScope.AllMonitors, 1_000_000);
        using var slow = pool.Subscribe(ScreenScope.AllMonitors, 1_000_000);
        Interlocked.Exchange(ref asked, 0);
        for (var i = 0; i < 20; i++) await fast.NextAsync(CancellationToken.None);
        using var limit = new CancellationTokenSource(10_000);
        var reading = Task.Run(async () => { while (!limit.IsCancellationRequested) await fast.NextAsync(limit.Token); }, CancellationToken.None);
        long last = -1;
        var resumed = false;
        while (!resumed)
        {
            var f = (await slow.NextAsync(limit.Token)).Frame!;
            Assert.True(f.Key || f.PtsMs == last + 1, $"{f.PtsMs} after {last}");
            resumed = f.Key && last > 0;
            last = f.PtsMs;
        }
        Assert.InRange(asked, 1, 3);
        limit.Cancel();
        try { await reading; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task A_dead_capture_ends_every_queue_and_the_next_viewer_gets_a_fresh_one()
    {
        int starts = 0, stops = 0;
        var pool = new SharedSourcePool(() => { Interlocked.Increment(ref starts); return new Src(starts == 1 ? 0 : int.MaxValue, onStop: () => Interlocked.Increment(ref stops)); });
        using var a = pool.Subscribe(ScreenScope.AllMonitors, 1_000_000);
        using var limit = new CancellationTokenSource(5000);
        await Assert.ThrowsAsync<System.Threading.Channels.ChannelClosedException>(async () => { while (true) await a.NextAsync(limit.Token); });
        using var b = pool.Subscribe(ScreenScope.AllMonitors, 1_000_000);
        Assert.NotNull((await b.NextAsync(limit.Token)).Frame);
        Assert.Equal(2, starts);
        a.Dispose();
        Assert.Equal(1, stops);
        Assert.Equal(1, pool.ActiveSourceCount);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(int.MaxValue, false)]
    public async Task A_failed_capture_is_started_again_but_not_for_ever(int failing, bool recovers)
    {
        var starts = 0;
        await using var h = await ScreenHost.StartAsync(source: () => new Src(Interlocked.Increment(ref starts) <= failing ? 3 : int.MaxValue),
            configure: o => o.IdleTimeout = TimeSpan.FromSeconds(30)); // this viewer stays silent; the restarts alone take 1.8 s
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "Laptop", [ScreenProtocol.FeaturePaused]));
        if (recovers)
        {
            for (var i = 0; i < 40; i++) await v.NextFrameAsync();
            Assert.Equal(2, starts);
            return;
        }
        for (var i = 0; i < 300 && h.Server.Active != null; i++) await Task.Delay(20);
        Assert.Null(h.Server.Active);
        Assert.Equal(4, starts);
    }

    private sealed class Turning(Func<(int W, int H)> size, Action onStart, Action onStop) : IScreenSource
    {
        private readonly Src _frames = new();
        private int _stopped;
        public VideoConfig Start(ScreenScope scope, int maxBitrate) { onStart(); return new("h264", size().W, size().H, 30, maxBitrate); }
        public async ValueTask<EncodedFrame?> NextAsync(CancellationToken ct) // like a phone: no picture once stopped, no error
        {
            try { return Volatile.Read(ref _stopped) == 1 ? null : await _frames.NextAsync(ct); }
            catch (OperationCanceledException) { return null; }
        }
        public void RequestKeyframe() => _frames.RequestKeyframe();
        public void SetBitrate(int bps) { }
        public void Stop() { if (Interlocked.Exchange(ref _stopped, 1) == 0) { Thread.Sleep(40); onStop(); } } // an encoder takes a moment to stop
    }

    [Fact]
    public async Task A_turned_phone_gives_every_viewer_one_new_capture_in_the_new_size()
    {
        var size = (W: 1088, H: 2400);
        int starts = 0, running = 0, most = 0;
        await using var h = await ScreenHost.StartAsync(source: () => new Turning(() => size,
            () => { Interlocked.Increment(ref starts); most = Math.Max(most, Interlocked.Increment(ref running)); },
            () => Interlocked.Decrement(ref running)), configure: o => o.MaxConcurrentViewers = 2);
        await using var a = await RawViewer.ConnectAsync(h.Server.Port);
        await a.ExpectStreamingAsync(await a.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "PC-1", [ScreenProtocol.FeaturePaused]));
        await using var b = await RawViewer.ConnectAsync(h.Server.Port);
        await b.ExpectStreamingAsync(await b.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "PC-2", [ScreenProtocol.FeaturePaused]));
        size = (2400, 1088);
        h.Server.RestartCapture();
        foreach (var v in new[] { a, b })
        {
            VideoConfig? got = null;
            for (var i = 0; i < 200 && got == null; i++) got = await v.Read() as VideoConfig;
            Assert.NotNull(got);
            Assert.Equal((2400, 1088), (got.Width, got.Height));
        }
        Assert.Equal(2, starts);
        Assert.Equal(1, most);
    }

    private sealed class Pausing : IScreenSource // three pictures, then none
    {
        private readonly Src _frames = new();
        private int _n;
        public VideoConfig Start(ScreenScope scope, int maxBitrate) => _frames.Start(scope, maxBitrate);
        public async ValueTask<EncodedFrame?> NextAsync(CancellationToken ct)
        {
            var f = await _frames.NextAsync(ct);
            return ++_n <= 3 ? f : null;
        }
        public void RequestKeyframe() => _frames.RequestKeyframe();
        public void SetBitrate(int bps) { }
        public void Stop() { }
    }

    [Fact]
    public async Task A_viewer_told_about_a_pause_hears_that_it_is_over_after_a_restart()
    {
        var starts = 0;
        await using var h = await ScreenHost.StartAsync(source: () => Interlocked.Increment(ref starts) == 1 ? new Pausing() : new Src());
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "PC-1", [ScreenProtocol.FeaturePaused]));
        async Task<bool> Hears(bool paused)
        {
            for (var i = 0; i < 40; i++)
            {
                var m = await v.Read();
                if (m is Paused p && p.On == paused) return true;
            }
            return false;
        }
        Assert.True(await Hears(true));
        h.Server.RestartCapture();
        Assert.True(await Hears(false), "the viewer still says the screen is locked");
    }

    [Fact]
    public async Task Turning_a_phone_again_and_again_never_looks_like_a_locked_screen()
    {
        await using var h = await ScreenHost.StartAsync(source: () => new Turning(() => (1088, 2400), () => { }, () => { }));
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "PC-1", [ScreenProtocol.FeaturePaused]));
        for (var turn = 0; turn < 25; turn++)
        {
            await v.NextFrameAsync();
            h.Server.RestartCapture();
            ScreenMessage m;
            do
            {
                m = await v.Read();
                Assert.False(m is Paused, $"turn {turn}: a pause was sent");
            } while (m is not VideoConfig);
        }
    }

    [Fact]
    public async Task Control_consent_and_the_stop_hotkey_with_two_viewers()
    {
        using var dir = new TempDir();
        var users = new UserStore(dir.Combine("users.json"));
        users.AddOrUpdate(ScreenHost.User, ScreenHost.Pass, dir.Path, false);
        var guard = new Guard();
        var server = new ScreenServer(new ScreenServerOptions { Port = 0, BindAddress = IPAddress.Loopback, Mode = ScreenMode.AskEveryTime, MaxConcurrentViewers = 2 },
            users, CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx")), new AllowedDevices(dir.Combine("d.json")), new ShareCodes(),
            () => new Src(), new FakeApprover(), inputFactory: () => new Injector(), guard: guard);
        await server.StartAsync(CancellationToken.None);
        try
        {
            string[] f = [ScreenProtocol.FeatureControl];
            await using var v1 = await RawViewer.ConnectAsync(server.Port);
            await v1.ExpectStreamingAsync(await v1.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "PC-1", f));
            var v2 = await RawViewer.ConnectAsync(server.Port);
            await v2.ExpectStreamingAsync(await v2.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "Phone-1", f));
            for (var i = 0; i < 100 && server.ActiveSessions.Count < 2; i++) await Task.Delay(20);
            Assert.False(server.SetControl(true)); // two could take it: the host must say who
            Assert.False(server.ControlActive);
            Guid Of(string device) => server.Viewers.Single(v => v.Session.Device == device).Session.Id;
            Assert.True(server.SetControl(Of("PC-1"), true));
            Assert.Equal(["PC-1"], server.Viewers.Where(v => v.HasControl).Select(v => v.Session.Device));
            Assert.True(server.SetControl(Of("Phone-1"), true));
            await v2.DisposeAsync();
            for (var i = 0; i < 150 && server.ActiveSessions.Count > 1; i++) await Task.Delay(20);
            Assert.True(server.ControlActive, "PC-1 lost control");
            Assert.True(guard.Running, "PC-1 still controls the PC but the stop hotkey and mouse watch are off");
            Assert.True(server.SetControl(Of("PC-1"), false));
            Assert.False(guard.Running);
        }
        finally { await server.StopAsync(); }
    }

    private sealed class Gate : IWindowGate
    {
        public bool Reached, FrontWorks;
        public int Fronts;
        public bool IsAt(long window, int x, int y) => Reached;
        public bool IsUnderMouse(long window) => Reached;
        public bool HasFocus(long window) => Reached;
        public void BringToFront(long window) { Fronts++; Reached |= FrontWorks; }
    }

    private static (SendInputInjector Injector, List<Native.INPUT[]> Sent) Injecting(Gate gate, ScreenScope scope)
    {
        var sent = new List<Native.INPUT[]>();
        var injector = new SendInputInjector(_ => new OutputRect(100, 100, 800, 600), gate, sent.Add);
        injector.SetArea(scope);
        return (injector, sent);
    }

    [Fact]
    public void One_shared_window_never_passes_clicks_wheel_or_keys_to_another_app()
    {
        var gate = new Gate();
        var (input, sent) = Injecting(gate, ScreenScope.ForWindow(42));
        input.Pointer(PointerAction.Down, 100, 100, MouseButton.Left, 0);
        input.Pointer(PointerAction.Wheel, 0, 0, MouseButton.Left, 120);
        input.Key(0x41, 0, true, false);
        Assert.Empty(sent);
        Assert.Equal(1, gate.Fronts); // asked once, not on every event
        input.Pointer(PointerAction.Up, 100, 100, MouseButton.Left, 0); // lifting is always safe
        input.Key(0x41, 0, false, false);
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public void One_shared_window_comes_to_the_front_and_then_gets_the_input()
    {
        var gate = new Gate { FrontWorks = true };
        var (input, sent) = Injecting(gate, ScreenScope.ForWindow(42));
        input.Key(0x41, 0, true, false);
        input.Pointer(PointerAction.Down, 100, 100, MouseButton.Left, 0);
        Assert.Equal(2, sent.Count);
        Assert.Equal(1, gate.Fronts);
    }

    [Fact]
    public void A_shared_monitor_takes_input_for_every_app()
    {
        var gate = new Gate();
        var (input, sent) = Injecting(gate, ScreenScope.AllMonitors);
        input.Key(0x41, 0, true, false);
        input.Pointer(PointerAction.Down, 100, 100, MouseButton.Left, 0);
        Assert.Equal(2, sent.Count);
        Assert.Equal(0, gate.Fronts);
    }

    /// <summary>Only looks at the real desktop; sends nothing.</summary>
    [Fact]
    public void The_real_gate_gives_focus_to_one_app_at_most()
    {
        var gate = new WindowGate();
        var windows = WindowEnumerator.ListWindows();
        var focused = windows.Where(w => gate.HasFocus(w.WindowHandle)).ToList();
        Assert.True(focused.Select(w => w.AppName).Distinct().Count() <= 1, string.Join(", ", focused.Select(w => w.AppName)));
        Assert.False(gate.HasFocus(0));
        output.WriteLine($"{windows.Count} windows, {focused.Count} with focus, {windows.Count(w => gate.IsAt(w.WindowHandle, w.X + w.Width / 2, w.Y + w.Height / 2))} seen at their middle");
    }

    /// <summary>The limit is the host's own: no setting, on either side, gets a third viewer in.</summary>
    [Fact]
    public async Task A_third_viewer_is_refused_whatever_the_settings_say_and_gets_in_when_one_leaves()
    {
        await using var h = await ScreenHost.StartAsync(source: () => new Src(), configure: o => o.MaxConcurrentViewers = 99);
        async Task<RawViewer> Join(string name)
        {
            var v = await RawViewer.ConnectAsync(h.Server.Port);
            await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, name, [ScreenProtocol.FeaturePaused]));
            return v;
        }
        await using var a = await Join("PC-1");
        var b = await Join("PC-2");
        await Assert.ThrowsAnyAsync<Exception>(() => Join("PC-3"));
        Assert.Equal(["PC-1", "PC-2"], h.Server.ActiveSessions.Select(s => s.Device).Order());
        Assert.NotNull(await a.NextFrameAsync()); // the two go on
        await b.DisposeAsync();
        for (var i = 0; i < 150 && h.Server.ActiveSessions.Count > 1; i++) await Task.Delay(20);
        await using var c = await Join("PC-3");
        Assert.Equal(2, h.Server.ActiveSessions.Count);
    }
}
