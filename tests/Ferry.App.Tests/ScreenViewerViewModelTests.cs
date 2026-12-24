using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Core.Remote;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

public sealed class FakeConnection : IScreenConnection
{
    public event Action<Ferry.Screen.Protocol.AudioState>? AudioStateChanged;
    public event Action<Ferry.Screen.Protocol.Audio>? AudioReceived;
    public void RaiseAudioState(Ferry.Screen.Protocol.AudioState s) => AudioStateChanged?.Invoke(s);
    public void RaiseAudio(Ferry.Screen.Protocol.Audio a) => AudioReceived?.Invoke(a);

    public Func<ScreenCredentials, IProgress<string>?, Task<VideoConfig>> OnConnect { get; set; } =
        (_, status) => { status?.Report("Streaming"); return Task.FromResult(new VideoConfig("h264", 1280, 720, 30, 4_000_000)); };
    public List<ScreenCredentials> Credentials { get; } = [];
    public Channel<EncodedFrame> Frames { get; } = Channel.CreateUnbounded<EncodedFrame>();
    public Exception? EndWith { get; set; }
    public string? AcceptedFingerprint { get; set; }
    public int KeyRequests;
    public bool Disposed;
    public event Action<VideoConfig>? ConfigChanged;
    public event Action<bool>? PausedChanged;
    public void Pause(bool on) => PausedChanged?.Invoke(on);
    public void RaiseConfig(VideoConfig config) => ConfigChanged?.Invoke(config);

    public Task<VideoConfig> ConnectAsync(ScreenCredentials credentials, IProgress<string>? status, CancellationToken ct)
    {
        Credentials.Add(credentials);
        return OnConnect(credentials, status);
    }

    public async IAsyncEnumerable<EncodedFrame> FramesAsync([EnumeratorCancellation] CancellationToken ct)
    {
        while (await Frames.Reader.WaitToReadAsync(ct))
            while (Frames.Reader.TryRead(out var f)) yield return f;
        if (EndWith != null) throw EndWith;
        ConfigChanged?.Invoke(new VideoConfig("h264", 1, 1, 1, 1));
    }

    public void End(Exception e)
    {
        EndWith = e;
        Frames.Writer.Complete();
    }

    public Task RequestKeyframeAsync(CancellationToken ct) { Interlocked.Increment(ref KeyRequests); return Task.CompletedTask; }

    // remote screen v2
    public event Action<MonitorList>? MonitorsChanged;
    public event Action<ControlState>? ControlChanged;
    public MonitorList? Monitors { get; private set; }
    public bool ControlAllowed { get; private set; }
    public System.Collections.Concurrent.ConcurrentQueue<int> Selected { get; } = new();
    public System.Collections.Concurrent.ConcurrentQueue<ScreenMessage> Inputs { get; } = new();
    public void RaiseMonitors(MonitorList list) { Monitors = list; MonitorsChanged?.Invoke(list); }
    public void RaiseControl(ControlState state) { ControlAllowed = state.Allowed; ControlChanged?.Invoke(state); }
    public Task SelectMonitorAsync(int index, CancellationToken ct) { Selected.Enqueue(index); return Task.CompletedTask; }
    public Task SendInputAsync(ScreenMessage input, CancellationToken ct) { Inputs.Enqueue(input); return Task.CompletedTask; }
    public ValueTask DisposeAsync() { Disposed = true; Frames.Writer.TryComplete(); return ValueTask.CompletedTask; }
}

public sealed class FakeDecoder : IScreenDecoder
{
    public bool Disposed;
    public Exception? Throw;
    public DecodedFrame? Decode(EncodedFrame frame) => Throw is { } e ? throw e : new(frame.PtsMs, 4, 2, new byte[4 * 2 * 4]);
    public void Dispose() => Disposed = true;
}

public class ScreenViewerViewModelTests
{
    private sealed class World
    {
        public FakeDialogs Dialogs { get; } = new();
        public List<FakeConnection> Connections { get; } = [];
        public List<string?> PinsGiven { get; } = [];
        public List<string> SavedPins { get; } = [];
        public FakeDecoder Decoder { get; } = new();
        public Action<FakeConnection> Setup { get; set; } = _ => { };
        public List<ViewerState> States { get; } = [];
        public ScreenViewerViewModel Vm { get; }

        public World(string? pin = null, IUiDispatcher? ui = null)
        {
            Vm = new ScreenViewerViewModel(new ScreenViewerTarget("Rig 4090", "10.0.0.5", 2122, pin, "ali", "rahsia123"),
                p =>
                {
                    PinsGiven.Add(p);
                    var c = new FakeConnection();
                    Setup(c);
                    Connections.Add(c);
                    return c;
                },
                () => Decoder, Dialogs, ui ?? new ImmediateDispatcher(), SavedPins.Add);
            States.Add(Vm.State); // the starting state
            Vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Vm.State) && (States.Count == 0 || States[^1] != Vm.State)) States.Add(Vm.State);
            };
        }
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Allow_goes_connecting_waiting_streaming_and_shows_frames()
    {
        var world = new World();
        var gate = new TaskCompletionSource();
        world.Setup = c => c.OnConnect = async (_, status) =>
        {
            status?.Report("Waiting for the host to allow…");
            await gate.Task;
            status?.Report("Streaming");
            return new VideoConfig("h264", 1280, 720, 30, 4_000_000);
        };
        var frames = new List<DecodedFrame>();
        world.Vm.FrameReady += frames.Add;
        var start = world.Vm.StartAsync();
        await UntilAsync(() => world.Vm.State == ViewerState.Waiting);
        Assert.Contains("Waiting", world.Vm.StatusText);
        gate.SetResult();
        await start;
        Assert.Equal([ViewerState.Connecting, ViewerState.Waiting, ViewerState.Streaming], world.States);
        Assert.Equal(ScreenCredentials.None, Assert.Single(world.Connections[0].Credentials)); // key first: no prompt
        Assert.Empty(world.Dialogs.ScreenCredentialPrompts);

        await world.Connections[0].Frames.Writer.WriteAsync(new EncodedFrame(0, true, new byte[100]), TestContext.Current.CancellationToken);
        await UntilAsync(() => frames.Count == 1);
        Assert.Equal((4, 2), (frames[0].Width, frames[0].Height));
        await world.Vm.DisposeAsync();
    }

    [Fact]
    public async Task The_viewer_says_the_host_screen_is_locked_while_paused()
    {
        var world = new World();
        await world.Vm.StartAsync();
        Assert.False(world.Vm.IsHostPaused);
        world.Connections[0].Pause(true);
        Assert.True(world.Vm.IsHostPaused);
        Assert.Equal("Host screen locked — waiting…", world.Vm.StatusText);
        world.Connections[0].Pause(false);
        Assert.False(world.Vm.IsHostPaused);
        Assert.DoesNotContain("locked", world.Vm.StatusText);
        Assert.Equal(ViewerState.Streaming, world.Vm.State);
        await world.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Deny_shows_the_host_declined()
    {
        var world = new World();
        world.Setup = c => c.OnConnect = (_, _) => throw new ScreenRefusedException("The host declined.");
        await world.Vm.StartAsync();
        Assert.Equal(ViewerState.Failed, world.Vm.State);
        Assert.Equal("The host declined.", world.Vm.Error);
        Assert.True(world.Connections[0].Disposed);
    }

    [Fact]
    public async Task Host_stop_ends_the_view_with_a_reason()
    {
        var world = new World();
        await world.Vm.StartAsync();
        world.Connections[0].End(new ScreenEndedException("stopped by host"));
        await UntilAsync(() => world.Vm.State == ViewerState.Ended);
        Assert.Equal("The host stopped sharing.", world.Vm.StatusText);
        Assert.True(world.Connections[0].Disposed);
        Assert.True(world.Decoder.Disposed);
    }

    [Theory]
    [InlineData("screen unavailable")]
    [InlineData("stopped by host")]
    public async Task A_session_that_ends_while_locked_drops_the_waiting_note(string reason)
    {
        var world = new World();
        await world.Vm.StartAsync();
        world.Connections[0].Pause(true);
        Assert.True(world.Vm.IsHostPaused);
        world.Connections[0].End(new ScreenEndedException(reason));
        await UntilAsync(() => world.Vm.State == ViewerState.Ended);
        Assert.False(world.Vm.IsHostPaused); // the overlay would hide the "why it ended" message
    }

    [Fact]
    public async Task A_connection_lost_while_locked_drops_the_waiting_note()
    {
        var world = new World();
        await world.Vm.StartAsync();
        world.Connections[0].Pause(true);
        world.Connections[0].End(new IOException("reset"));
        await UntilAsync(() => world.Vm.State == ViewerState.Ended);
        Assert.Equal("Connection lost.", world.Vm.StatusText);
        Assert.False(world.Vm.IsHostPaused);
    }

    [Fact]
    public async Task A_decoder_that_gives_up_says_why_instead_of_connection_lost()
    {
        var world = new World();
        world.Decoder.Throw = new DecoderFailedException("This phone can't decode the host's video.");
        await world.Vm.StartAsync();
        await world.Connections[0].Frames.Writer.WriteAsync(new EncodedFrame(0, true, new byte[100]), TestContext.Current.CancellationToken);
        await UntilAsync(() => world.Vm.State == ViewerState.Ended);
        Assert.Equal("This phone can't decode the host's video.", world.Vm.StatusText);
    }

    [Fact]
    public async Task An_unexpected_decoder_error_ends_the_session_instead_of_freezing()
    {
        var world = new World();
        world.Decoder.Throw = new ArgumentException("Plane too small.");
        await world.Vm.StartAsync();
        await world.Connections[0].Frames.Writer.WriteAsync(new EncodedFrame(0, true, new byte[100]), TestContext.Current.CancellationToken);
        await UntilAsync(() => world.Vm.State == ViewerState.Ended);
        Assert.Equal("The picture stopped: the video couldn't be shown. Open the screen again.", world.Vm.StatusText);
        Assert.True(world.Connections[0].Disposed);
    }

    [Theory]
    [InlineData("screen unavailable", "The host's screen can't be shown right now (locked, at the sign-in screen, or the monitor is gone).")]
    [InlineData("host error", "Something went wrong on the host; sharing stopped.")]
    [InlineData("device revoked", "The host removed this device.")]
    public async Task Host_endings_are_explained(string reason, string text)
    {
        var world = new World();
        await world.Vm.StartAsync();
        world.Connections[0].End(new ScreenEndedException(reason));
        await UntilAsync(() => world.Vm.State == ViewerState.Ended);
        Assert.Equal(text, world.Vm.StatusText);
    }

    [Fact]
    public async Task A_host_that_cannot_capture_after_allowing_is_explained()
    {
        var world = new World();
        world.Setup = c => c.OnConnect = (_, _) => throw new ScreenRefusedException("screen unavailable");
        await world.Vm.StartAsync();
        Assert.Equal("The host's screen can't be shown right now (locked, at the sign-in screen, or the monitor is gone).", world.Vm.Error);
    }

    [Fact]
    public async Task Credentials_are_asked_only_when_key_login_is_refused()
    {
        var world = new World();
        world.Setup = c => c.OnConnect = (creds, status) => creds == ScreenCredentials.None
            ? throw new ScreenCredentialsRequiredException()
            : Task.FromResult(new VideoConfig("h264", 1280, 720, 30, 4_000_000));
        world.Dialogs.ScreenCredentialsAnswer = new ScreenCredentials(null, null, "123456");
        await world.Vm.StartAsync();
        Assert.Equal(ViewerState.Streaming, world.Vm.State);
        Assert.Equal(("10.0.0.5", "ali", "rahsia123"), Assert.Single(world.Dialogs.ScreenCredentialPrompts)); // prefilled from the site
        Assert.Equal(2, world.Connections.Count);
        Assert.Equal("123456", world.Connections[1].Credentials.Single().Code);
        Assert.True(world.Connections[0].Disposed);
        await world.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Cancelling_the_credentials_prompt_stops_without_retrying()
    {
        var world = new World();
        world.Setup = c => c.OnConnect = (_, _) => throw new ScreenCredentialsRequiredException();
        world.Dialogs.ScreenCredentialsAnswer = null;
        await world.Vm.StartAsync();
        Assert.Equal(ViewerState.Failed, world.Vm.State);
        Assert.Single(world.Connections);
    }

    [Fact]
    public async Task A_fingerprint_mismatch_shows_the_error_and_never_sends_credentials()
    {
        var world = new World(pin: "AA:BB");
        world.Setup = c => c.OnConnect = (_, _) => throw new FingerprintMismatchException("10.0.0.5", "AA:BB", "CC:DD");
        await world.Vm.StartAsync();
        Assert.Equal(ViewerState.Failed, world.Vm.State);
        Assert.Contains("changed", world.Vm.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["AA:BB"], world.PinsGiven);
        Assert.Equal(ScreenCredentials.None, Assert.Single(world.Connections[0].Credentials));
        Assert.Empty(world.Dialogs.ScreenCredentialPrompts);
        Assert.Empty(world.SavedPins);
    }

    [Fact]
    public async Task An_untrusted_certificate_fails_without_a_pin()
    {
        var world = new World();
        world.Setup = c => c.OnConnect = (_, _) => throw new AuthenticationException("Certificate of 10.0.0.5 was not trusted.");
        await world.Vm.StartAsync();
        Assert.Equal(ViewerState.Failed, world.Vm.State);
        Assert.Empty(world.SavedPins);
    }

    [Fact]
    public async Task The_pin_is_saved_after_the_user_accepts()
    {
        var world = new World();
        world.Setup = c => c.AcceptedFingerprint = "11:22:33";
        await world.Vm.StartAsync();
        Assert.Equal(["11:22:33"], world.SavedPins);
        Assert.Equal([null], world.PinsGiven);
        await world.Vm.DisposeAsync();
    }

    [Fact]
    public async Task An_unreachable_host_is_an_error_not_a_crash()
    {
        var world = new World();
        world.Setup = c => c.OnConnect = (_, _) => throw new System.Net.Sockets.SocketException(10061);
        await world.Vm.StartAsync();
        Assert.Equal(ViewerState.Failed, world.Vm.State);
        Assert.Contains("10.0.0.5:2122", world.Vm.Error);
    }

    [Fact]
    public async Task Refresh_asks_for_a_key_frame_and_disconnect_closes()
    {
        var world = new World();
        var closed = 0;
        world.Vm.CloseRequested += () => closed++;
        await world.Vm.StartAsync();
        await world.Vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(1, world.Connections[0].KeyRequests);
        await world.Vm.DisconnectCommand.ExecuteAsync(null);
        Assert.True(world.Connections[0].Disposed);
        Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public async Task Closing_the_window_disposes_the_client()
    {
        var world = new World(ui: new AvaloniaUiDispatcher()); // frames reach the window on the UI thread, as in the app
        await world.Vm.StartAsync();
        var window = new ScreenViewerWindow { DataContext = world.Vm };
        window.Show();
        await world.Connections[0].Frames.Writer.WriteAsync(new EncodedFrame(0, true, new byte[10]), TestContext.Current.CancellationToken);
        for (var i = 0; i < 50 && window.Picture.Source == null; i++) { await Task.Delay(10, TestContext.Current.CancellationToken); Dispatcher.UIThread.RunJobs(); }
        Assert.NotNull(window.Picture.Source); // frames reach the bitmap
        window.Close();
        await UntilAsync(() => world.Connections[0].Disposed);
    }

    [AvaloniaFact]
    public async Task Viewer_status_text_is_fully_visible_at_min_width()
    {
        var world = new World();
        await world.Vm.StartAsync();
        var window = new ScreenViewerWindow { DataContext = world.Vm, Width = 480, Height = 320 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var status = window.StatusLine;
        var bar = status.FindAncestorOfType<Border>()!;
        var left = status.TranslatePoint(new Point(0, 0), bar)!.Value.X;
        Assert.True(left >= 14 - 0.5, $"status text starts at {left}, inside the bar's padding");
        Assert.True(status.TranslatePoint(new Point(0, 0), window)!.Value.X >= 14 - 0.5);
        var header = (Grid)bar.Child!;
        var firstLeft = header.Children.Min(c => c.TranslatePoint(new Point(0, 0), window)!.Value.X);
        Assert.True(firstLeft >= 14 - 0.5, $"header content starts {firstLeft} px from the window edge (needs 14)");
        var refreshLeft = window.RefreshButton.TranslatePoint(new Point(0, 0), bar)!.Value.X;
        Assert.True(left + status.Bounds.Width <= refreshLeft + 0.5, "status text runs under the buttons");
        Assert.Equal(TextTrimming.CharacterEllipsis, status.TextTrimming); // long text loses its end, never its start
        window.Close();
    }

    [AvaloniaFact]
    public async Task Paused_host_shows_the_locked_overlay_over_the_picture()
    {
        var world = new World();
        await world.Vm.StartAsync();
        var window = new ScreenViewerWindow { DataContext = world.Vm, Width = 800, Height = 600 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.PausedOverlay.IsEffectivelyVisible);
        world.Connections[0].Pause(true);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.PausedOverlay.IsEffectivelyVisible);
        Assert.Contains(window.PausedOverlay.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Host screen locked — waiting…");
        world.Connections[0].Pause(false);
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.PausedOverlay.IsEffectivelyVisible);
        window.Close();
    }

    private sealed class TrustOnce : ICertificateTrust
    {
        public int Asked;
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) { Asked++; return Task.FromResult(true); }
    }

    [Fact]
    public async Task End_to_end_over_loopback_sign_in_allow_stream_and_bye()
    {
        await using var host = new ScreenWorld();
        host.Vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => host.Vm.IsListening);
        host.Dialogs.ApprovalAnswer = Approval.AllowOnce;

        var viewerDialogs = new FakeDialogs { ScreenCredentialsAnswer = new ScreenCredentials("ali", "rahsia123", null) };
        var trust = new TrustOnce();
        var identity = Ferry.Screen.Auth.DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        var pins = new List<string>();
        var target = new ScreenViewerTarget("Rig", "127.0.0.1", host.Vm.ActualPort, null, "ali", null);
        var decoder = new FakeDecoder();
        var viewer = new ScreenViewerViewModel(target, pin => new ScreenClient(target.Host, target.Port, pin, trust, identity, "Test laptop"),
            () => decoder, viewerDialogs, new ImmediateDispatcher(), pins.Add);
        var frames = 0;
        viewer.FrameReady += _ => Interlocked.Increment(ref frames);

        await viewer.StartAsync().WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        Assert.Equal(ViewerState.Streaming, viewer.State);
        Assert.Equal(1, trust.Asked); // the certificate was asked about once, not again on the sign-in retry
        var pin = Assert.Single(pins);
        Assert.Equal(("127.0.0.1", "ali", (string?)null), Assert.Single(viewerDialogs.ScreenCredentialPrompts));
        Assert.Equal("Test laptop", Assert.Single(host.Dialogs.Approvals).Device);
        await ScreenWorld.UntilAsync(() => Volatile.Read(ref frames) >= 3 && host.Vm.IsSharing);
        Assert.Equal("Test laptop", host.Vm.SessionDevice);

        await viewer.DisconnectCommand.ExecuteAsync(null); // Bye: the host sees the viewer leave
        await ScreenWorld.UntilAsync(() => !host.Vm.IsSharing);
        Assert.True(decoder.Disposed);
        Assert.Matches("^[0-9A-F]{2}(:[0-9A-F]{2}){31}$", pin); // same canonical form as the FTP pin
    }

    [Fact]
    public void Rotate_cycles_90_degrees_and_updates_label()
    {
        var world = new World();
        Assert.Equal(0, world.Vm.RotationDegrees);
        Assert.Equal("Rotate", world.Vm.RotationText);
        world.Vm.RotateCommand.Execute(null);
        Assert.Equal(90, world.Vm.RotationDegrees);
        Assert.Equal("Rotate 90°", world.Vm.RotationText);
        world.Vm.RotateCommand.Execute(null);
        world.Vm.RotateCommand.Execute(null);
        world.Vm.RotateCommand.Execute(null);
        Assert.Equal(0, world.Vm.RotationDegrees);
    }
}
