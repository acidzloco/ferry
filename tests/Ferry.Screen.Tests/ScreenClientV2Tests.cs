using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Viewer;

namespace Ferry.Screen.Tests;

public class ScreenClientV2Tests
{
    private static readonly ScreenCredentials Password = new(ScreenHost.User, ScreenHost.Pass, null);

    private sealed class Trust : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(true);
    }

    private static ScreenClient Client(ScreenHost h, bool monitors, bool control) =>
        new("127.0.0.1", h.Server.Port, h.Fingerprint, new Trust(), DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Laptop",
            wantAudio: false, wantMonitors: monitors, wantControl: control);

    private static async Task WaitUntil(Func<bool> condition, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("condition not met");
            await Task.Delay(20);
        }
    }

    /// <summary>Consumes frames in the background (as the viewer window does) until disposed.</summary>
    private static async Task<IAsyncDisposable> PumpFrames(ScreenClient c)
    {
        var cts = new CancellationTokenSource();
        var task = Task.Run(async () =>
        {
            try { await foreach (var _ in c.FramesAsync(cts.Token)) { } }
            catch (Exception) { /* ended */ }
        });
        await Task.Yield();
        return new Stop(cts, task);
    }

    private sealed class Stop(CancellationTokenSource cts, Task task) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            cts.Cancel();
            try { await task.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        }
    }

    [Fact]
    public async Task The_viewer_sees_the_monitor_list_and_can_pick_a_monitor()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var c = Client(h, monitors: true, control: false);
        var lists = new System.Collections.Concurrent.ConcurrentQueue<MonitorList>();
        c.MonitorsChanged += lists.Enqueue;
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var _ = await PumpFrames(c);
        await WaitUntil(() => c.Monitors is { CanChoose: true });
        Assert.Equal(2, c.Monitors!.Monitors.Length);

        await c.SelectMonitorAsync(1, CancellationToken.None);
        await WaitUntil(() => c.Monitors?.Selected == 1);
        await WaitUntil(() => c.Config?.Width == 1001);
        Assert.Contains(lists, l => l.Selected == 1);
    }

    [Fact]
    public async Task A_viewer_that_did_not_ask_for_monitors_never_gets_a_list()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ViewerMayChooseMonitor = true);
        await using var c = Client(h, monitors: false, control: false);
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var _ = await PumpFrames(c);
        await Task.Delay(300);
        Assert.Null(c.Monitors);
        await c.SelectMonitorAsync(1, CancellationToken.None); // ignored: the host never offered a picker
        await Task.Delay(300);
        Assert.NotNull(h.Server.Active);
        Assert.Single(h.Log.Starts);
    }

    [Fact]
    public async Task A_new_viewer_with_an_old_host_shows_no_picker_and_no_control()
    {
        await using var h = await ScreenHost.StartAsync(o => { o.ViewerMayChooseMonitor = true; o.SendMonitors = false; o.SendControl = false; });
        await using var c = Client(h, monitors: true, control: true);
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var _ = await PumpFrames(c);
        await Task.Delay(300);
        Assert.Null(c.Monitors);
        Assert.False(c.ControlAllowed);
        Assert.False(h.Server.ActiveCanControl);
        // Nothing the old host doesn't know is ever sent: the session survives.
        await c.SelectMonitorAsync(1, CancellationToken.None);
        await c.SendInputAsync(new Key(0x41, 0, true, false), CancellationToken.None);
        await Task.Delay(300);
        Assert.NotNull(h.Server.Active);
    }

    [Fact]
    public async Task Control_state_reaches_the_viewer_and_its_input_reaches_the_host()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var c = Client(h, monitors: true, control: true);
        var states = new System.Collections.Concurrent.ConcurrentQueue<ControlState>();
        c.ControlChanged += states.Enqueue;
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var _ = await PumpFrames(c);
        await WaitUntil(() => h.Server.ActiveCanControl);

        await c.SendInputAsync(new Key(0x41, 0, true, false), CancellationToken.None); // not allowed yet: not even sent
        h.Server.SetControl(true);
        await WaitUntil(() => c.ControlAllowed);
        await c.SendInputAsync(new Key(0x42, 0, true, false), CancellationToken.None);
        await c.SendInputAsync(new ReleaseAll(), CancellationToken.None);
        await WaitUntil(() => h.Input.Calls.Contains("key 42 up"));
        Assert.DoesNotContain("key 41 down", h.Input.Calls);

        h.Server.SetControl(false);
        await WaitUntil(() => !c.ControlAllowed);
        Assert.Equal([true, false], states.Select(s => s.Allowed));
        Assert.Equal("stopped by host", states.Last().Reason);
    }

    [Fact]
    public async Task Only_input_messages_go_through_send_input()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var c = Client(h, monitors: false, control: true);
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentException>(() => c.SendInputAsync(new Bye("x"), CancellationToken.None));
    }

    [Fact]
    public async Task Hello_announces_exactly_the_asked_features()
    {
        await using var h = await ScreenHost.StartAsync();
        await using (var c = Client(h, monitors: true, control: false))
        {
            await c.ConnectAsync(Password, null, CancellationToken.None);
            await using var _ = await PumpFrames(c);
            await WaitUntil(() => c.Monitors != null);
            Assert.False(h.Server.ActiveCanControl);
        }
        await WaitUntil(() => h.Server.Active == null);
        await using (var c = Client(h, monitors: false, control: true))
        {
            await c.ConnectAsync(Password, null, CancellationToken.None);
            await WaitUntil(() => h.Server.ActiveCanControl);
        }
    }

    [Fact]
    public async Task Fakes_written_before_v2_still_satisfy_the_connection_interface()
    {
        IScreenConnection old = new OldFake();
        Assert.Null(old.Monitors);
        Assert.False(old.ControlAllowed);
        await old.SelectMonitorAsync(1, CancellationToken.None);
        await old.SendInputAsync(new ReleaseAll(), CancellationToken.None);
        old.MonitorsChanged += _ => { };
        old.ControlChanged += _ => { };
    }

    private sealed class OldFake : IScreenConnection
    {
        public string? AcceptedFingerprint => null;
        public event Action<VideoConfig>? ConfigChanged { add { } remove { } }
        public event Action<bool>? PausedChanged { add { } remove { } }
        public event Action<AudioState>? AudioStateChanged { add { } remove { } }
        public event Action<Audio>? AudioReceived { add { } remove { } }
        public Task<VideoConfig> ConnectAsync(ScreenCredentials credentials, IProgress<string>? status, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<EncodedFrame> FramesAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task RequestKeyframeAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
