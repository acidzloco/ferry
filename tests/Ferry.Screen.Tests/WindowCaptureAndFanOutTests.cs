using System.Collections.Concurrent;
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

public class WindowCaptureAndFanOutTests
{
    [Fact]
    public async Task CaptureSource_and_SelectMonitor_SourceId_round_trip_wire_codec()
    {
        var list = new MonitorList(
            [new MonitorEntry(0, "Monitor 1", 1920, 1080, true, 0, 0)],
            -1,
            true)
        {
            SelectedSourceId = "window:4242",
            Sources =
            [
                new CaptureSource("monitor:0", CaptureSourceKind.Monitor, "Monitor 1", "", 1920, 1080, MonitorIndex: 0, Primary: true),
                new CaptureSource("window:4242", CaptureSourceKind.Window, "MetaTrader 5 — XAUUSD", "terminal64", 1280, 720, WindowHandle: 4242, X: -1200, Y: 100),
            ],
        };
        var select = new SelectMonitor(-1) { SourceId = "window:4242" };

        using var ms = new MemoryStream();
        await ScreenCodec.WriteAsync(ms, list, CancellationToken.None);
        await ScreenCodec.WriteAsync(ms, select, CancellationToken.None);
        ms.Position = 0;

        var readList = Assert.IsType<MonitorList>(await ScreenCodec.ReadAsync(ms, CancellationToken.None));
        Assert.Equal("window:4242", readList.SelectedSourceId);
        Assert.NotNull(readList.Sources);
        Assert.Equal(2, readList.Sources!.Length);
        Assert.Equal(CaptureSourceKind.Window, readList.Sources[1].Kind);
        Assert.Equal(4242, readList.Sources[1].WindowHandle);
        Assert.Equal("terminal64", readList.Sources[1].AppName);

        var readSelect = Assert.IsType<SelectMonitor>(await ScreenCodec.ReadAsync(ms, CancellationToken.None));
        Assert.Equal("window:4242", readSelect.SourceId);
    }

    [Theory]
    [InlineData("monitor:all", true, CaptureSourceKind.Monitor, null, null)]
    [InlineData("monitor:2", true, CaptureSourceKind.Monitor, 2, null)]
    [InlineData("window:123456", true, CaptureSourceKind.Window, null, 123456L)]
    [InlineData("window:0", false, CaptureSourceKind.Monitor, null, null)]
    [InlineData("window:-5", false, CaptureSourceKind.Monitor, null, null)]
    [InlineData("bogus", false, CaptureSourceKind.Monitor, null, null)]
    public void ScreenScope_parses_and_validates_source_ids(string id, bool ok, CaptureSourceKind kind, int? mon, long? hwnd)
    {
        Assert.Equal(ok, ScreenScope.TryParseSourceId(id, out var scope));
        if (!ok) return;
        Assert.Equal(kind, scope.Kind);
        Assert.Equal(mon, scope.MonitorIndex);
        Assert.Equal(hwnd, scope.WindowHandle);
        Assert.Equal(id, scope.SourceId);
    }

    private sealed class CountingSource(Action<ScreenScope> onStart, Action onStop, Action onKey, Func<bool>? isClosed = null) : IScreenSource
    {
        private long _pts;
        private volatile bool _key = true;
        public VideoConfig Start(ScreenScope scope, int maxBitrate)
        {
            onStart(scope);
            return new VideoConfig("h264", scope.WindowHandle != null ? 800 : 1920, scope.WindowHandle != null ? 600 : 1080, 30, maxBitrate);
        }

        public async ValueTask<EncodedFrame?> NextAsync(CancellationToken ct)
        {
            await Task.Delay(10, ct);
            if (isClosed?.Invoke() == true) return null;
            var k = _key;
            _key = false;
            _pts += 33;
            return new EncodedFrame(_pts, k, new byte[] { 0, 0, 0, 1, (byte)(k ? 0x65 : 0x41) });
        }

        public bool SourceClosed => isClosed?.Invoke() == true;
        public void RequestKeyframe() { _key = true; onKey(); }
        public void SetBitrate(int bps) { }
        public void Stop() => onStop();
    }

    [Fact]
    public async Task SharedSourcePool_fans_out_single_encoder_and_tears_down_at_zero_subscribers()
    {
        int starts = 0, stops = 0, keyReqs = 0;
        var pool = new SharedSourcePool(() => new CountingSource(
            _ => Interlocked.Increment(ref starts),
            () => Interlocked.Increment(ref stops),
            () => Interlocked.Increment(ref keyReqs)));

        var winScope = ScreenScope.ForWindow(9999);
        Assert.Equal(0, pool.ActiveSourceCount);

        // 0 -> 1 starts lazily
        var lease1 = pool.Subscribe(winScope, 4_000_000);
        Assert.Equal(1, starts);
        Assert.Equal(1, pool.ActiveSourceCount);
        Assert.Equal(1, pool.SubscriberCount("window:9999"));

        // 1 -> 2 shares the SAME encoder and requests a keyframe for the joining device
        var lease2 = pool.Subscribe(winScope, 2_000_000);
        Assert.Equal(1, starts);
        Assert.Equal(1, pool.ActiveSourceCount);
        Assert.Equal(2, pool.SubscriberCount("window:9999"));
        Assert.Equal(1, keyReqs);

        // Both subscribers receive frames from the shared pass
        var f1 = await lease1.NextAsync(CancellationToken.None);
        var f2 = await lease2.NextAsync(CancellationToken.None);
        Assert.NotNull(f1.Frame);
        Assert.NotNull(f2.Frame);

        // 2 -> 1 keeps encoder alive
        lease1.Dispose();
        Assert.Equal(0, stops);
        Assert.Equal(1, pool.ActiveSourceCount);
        Assert.Equal(1, pool.SubscriberCount("window:9999"));

        // 1 -> 0 tears down immediately
        lease2.Dispose();
        Assert.Equal(1, stops);
        Assert.Equal(0, pool.ActiveSourceCount);
        Assert.Equal(0, pool.SubscriberCount("window:9999"));
    }

    [Fact]
    public async Task Multi_viewer_fan_out_and_window_close_auto_fallback_to_all_monitors()
    {
        using var dir = new TempDir();
        var users = new UserStore(dir.Combine("users.json"));
        users.AddOrUpdate(ScreenHost.User, ScreenHost.Pass, dir.Path, false);
        var allowed = new AllowedDevices(dir.Combine("screen-devices.json"));
        var cert = CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx"));
        var approver = new FakeApprover();
        var starts = new ConcurrentQueue<ScreenScope>();
        var windowClosed = false;

        var options = new ScreenServerOptions
        {
            Port = 0,
            BindAddress = IPAddress.Loopback,
            Mode = ScreenMode.AskEveryTime,
            ViewerMayChooseMonitor = true,
            MaxConcurrentViewers = 8,
            ApprovalTimeout = TimeSpan.FromSeconds(5),
            IdleTimeout = TimeSpan.FromSeconds(5),
        };
        var monitors = new List<MonitorEntry> { new(0, "Monitor 1 — 1920×1080 (main)", 1920, 1080, true) };
        var windows = new List<CaptureSource>
        {
            new("window:4242", CaptureSourceKind.Window, "VS Code — Ferry", "Code", 1280, 720, WindowHandle: 4242),
        };

        var server = new ScreenServer(options, users, cert, allowed, new ShareCodes(),
            () => new CountingSource(s => starts.Enqueue(s), () => { }, () => { }, () => windowClosed),
            approver,
            monitors: () => monitors,
            windows: () => windowClosed ? [] : windows);
        await server.StartAsync(CancellationToken.None);
        try
        {
            string[] features = [ScreenProtocol.FeaturePaused, ScreenProtocol.FeatureMonitors, ScreenProtocol.FeatureWindows];
            await using var v1 = await RawViewer.ConnectAsync(server.Port);
            await v1.ExpectStreamingAsync(await v1.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "PC-1", features));
            var list1 = await v1.NextAsync<MonitorList>();
            Assert.Equal("monitor:all", list1.SelectedSourceId);
            Assert.Contains(list1.Sources!, s => s.Id == "window:4242");

            // Second concurrent viewer connects and shares the exact same monitor:all encoder!
            await using var v2 = await RawViewer.ConnectAsync(server.Port);
            await v2.ExpectStreamingAsync(await v2.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, "Phone-1", features));
            var list2 = await v2.NextAsync<MonitorList>();
            Assert.Equal("monitor:all", list2.SelectedSourceId);
            Assert.Equal(2, server.ActiveSessions.Count);
            Assert.Equal(1, server.ActiveSourceCount);
            Assert.Single(starts); // 1 shared encode pass for both devices!

            // Viewer 2 switches to app window 4242
            await v2.Send(new SelectMonitor(-1) { SourceId = "window:4242" });
            VideoConfig? winCfg = null;
            MonitorList? winList = null;
            for (var i = 0; i < 40 && (winCfg == null || winList == null); i++)
            {
                var m = await v2.NextNonFrameAsync();
                if (m is VideoConfig c && c.Width == 800) winCfg = c;
                else if (m is MonitorList ml && ml.SelectedSourceId == "window:4242") winList = ml;
            }
            Assert.NotNull(winCfg);
            Assert.NotNull(winList);
            Assert.Equal(2, server.ActiveSourceCount); // monitor:all + window:4242

            // Now simulate closing the app window on the host -> Viewer 2 auto-falls back to All monitors!
            windowClosed = true;
            MonitorList? fallbackList = null;
            for (var i = 0; i < 40 && fallbackList == null; i++)
            {
                var m = await v2.NextNonFrameAsync();
                if (m is MonitorList ml && ml.SelectedSourceId == "monitor:all") fallbackList = ml;
            }
            Assert.NotNull(fallbackList);
            // Viewer 1 kept streaming All monitors uninterrupted!
            Assert.NotNull(await v1.NextFrameAsync());
        }
        finally
        {
            await server.StopAsync();
        }
        Assert.Equal(0, server.ActiveSourceCount);
    }

    [Fact]
    public void WindowClientToVirtualDesktop_maps_negative_monitor_coordinates_accurately()
    {
        // Left monitor at X=-1920..0, main monitor at X=0..1920 (total virtual screen -1920..1920, width=3840, height=1080)
        var vs = new OutputRect(-1920, 0, 3840, 1080);
        // App window sitting on the left negative-X monitor: X=-1420, Y=100, W=1000, H=800
        var winClient = new OutputRect(-1420, 100, 1000, 800);

        // Top-left of window (0, 0) -> pixel (-1420, 100) -> virtual-desktop normalized
        var (lx, ly) = PointerMath.WindowClientToVirtualDesktop(0, 0, winClient, vs);
        Assert.InRange(lx, (int)Math.Round(500.0 / 3839 * 65535) - 2, (int)Math.Round(500.0 / 3839 * 65535) + 2);
        Assert.InRange(ly, (int)Math.Round(100.0 / 1079 * 65535) - 2, (int)Math.Round(100.0 / 1079 * 65535) + 2);

        // Bottom-right of window (65535, 65535) -> pixel (-421, 899)
        var (rx, ry) = PointerMath.WindowClientToVirtualDesktop(65535, 65535, winClient, vs);
        Assert.True(rx > lx);
        Assert.True(ry > ly);
    }

    [Fact]
    public void WindowCapture_FitEven_clamps_and_produces_even_dimensions()
    {
        var (w1, h1) = WindowCapture.FitEven(1365, 767, 1920);
        Assert.Equal(0, w1 % 2);
        Assert.Equal(0, h1 % 2);
        Assert.InRange(w1, 1364, 1366);

        var (w2, h2) = WindowCapture.FitEven(3840, 2160, 1920);
        Assert.Equal((1920, 1080), (w2, h2));
    }
}
