using Avalonia.VisualTree;
using Avalonia.Controls;
using System.Net;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public sealed class ScreenWorld : IAsyncDisposable
{
    private sealed class TrustAll : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(true);
    }

    public TempDir Dir { get; } = new();
    public AppSettings Settings { get; } = new();
    public List<string> SavedJson { get; } = [];
    public FakeDialogs Dialogs { get; } = new();
    public RecordingLog Log { get; } = new();
    public ManualTicker Ticker { get; } = new();
    public AppPaths Paths { get; }
    public RemoteScreenViewModel Vm { get; }
    public AppRecordingInjector Input { get; } = new();
    public AppFakeGuard Guard { get; } = new();
    private readonly List<ScreenClient> _clients = [];

    public ScreenWorld(TimeProvider? time = null, bool supported = true, AppSettings? settings = null, bool soundDevice = true)
    {
        if (settings != null) Settings = settings;
        Paths = new AppPaths(Dir.Path);
        var users = new UserStore(Paths.Users);
        users.AddOrUpdate("ali", "rahsia123", Dir.Path, readOnly: true);
        Vm = new RemoteScreenViewModel(Paths, () => Settings, s => { lock (SavedJson) SavedJson.Add(JsonSerializer.Serialize(s)); }, users,
            new ImmediateDispatcher(), Dialogs, Log, supported ? () => new FakeScreenSource() : null,
            monitors: () => ["Monitor 1 — 1920×1080", "Monitor 2 — 2560×1440"], ticker: Ticker, time: time,
            audioSource: soundDevice ? () => new FakeAppAudioSource() : null,
            monitorEntries: () => [new MonitorEntry(0, "Monitor 1 — 1920×1080 (main)", 1920, 1080, true), new MonitorEntry(1, "Monitor 2 — 2560×1440", 2560, 1440, false)],
            inputInjector: () => Input, inputGuard: Guard)
        {
            ConfigureOptions = o => { o.Port = 0; o.BindAddress = IPAddress.Loopback; },
        };
    }

    public async Task<ScreenClient> ConnectAsync(ScreenCredentials credentials, string name = "Test phone", bool wantAudio = false,
        bool wantMonitors = false, bool wantControl = false)
    {
        var client = new ScreenClient("127.0.0.1", Vm.ActualPort, null, new TrustAll(),
            DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), name, wantAudio, wantMonitors, wantControl);
        _clients.Add(client);
        await client.ConnectAsync(credentials, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        return client;
    }

    public static async Task UntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _clients) await c.DisposeAsync();
        await Vm.DisposeAsync();
        Dir.Dispose();
    }
}

public class RemoteScreenViewModelTests
{
    [Fact]
    public async Task Mode_persists_and_off_ends_the_session()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        Assert.Equal(ScreenMode.Off, vm.Mode);
        Assert.False(vm.IsListening);

        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        Assert.Equal(ScreenMode.AskEveryTime, world.Settings.Screen.Mode);
        Assert.Contains("\"Mode\":1", world.SavedJson[^1]);

        var client = await world.ConnectAsync(new ScreenCredentials("ali", "rahsia123", null));
        await ScreenWorld.UntilAsync(() => vm.IsSharing);
        Assert.Equal("Test phone", vm.SessionDevice);
        Assert.Equal(("Test phone", "127.0.0.1"), Assert.Single(world.Dialogs.Approvals));

        // Read the stream the whole time, as a real viewer does: a viewer that stops reading can lose the Bye
        // (its later heartbeat meets the host's closed socket, the reset discards unread data on Windows).
        var reading = Task.Run(async () =>
        {
            await foreach (var _ in client.FramesAsync(CancellationToken.None).WithCancellation(new CancellationTokenSource(10_000).Token)) { }
        }, TestContext.Current.CancellationToken);
        vm.Mode = ScreenMode.Off;
        await ScreenWorld.UntilAsync(() => !vm.IsSharing && !vm.IsListening);
        var ended = await Assert.ThrowsAsync<ScreenEndedException>(() => reading);
        Assert.Equal("remote screen turned off", ended.Reason);
        Assert.Equal(ScreenMode.Off, world.Settings.Screen.Mode);
    }

    [Fact]
    public async Task The_saved_mode_is_back_after_a_restart()
    {
        var settings = new AppSettings();
        settings.Screen.Mode = ScreenMode.OnlyAllowedDevices;
        await using var world = new ScreenWorld(settings: settings);
        Assert.Equal(ScreenMode.OnlyAllowedDevices, world.Vm.Mode);
        Assert.False(world.Vm.IsListening);
        await world.Vm.StartAsync();
        Assert.True(world.Vm.IsListening);
        Assert.Empty(world.SavedJson); // loading is not a change
    }

    [Fact]
    public async Task Revoke_removes_the_device_and_ends_its_session()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        world.Dialogs.ApprovalAnswer = Approval.AlwaysAllow;
        await world.ConnectAsync(new ScreenCredentials("ali", "rahsia123", null));
        await ScreenWorld.UntilAsync(() => vm.IsSharing && vm.Devices.Count == 1);
        Assert.Equal("Test phone", vm.Devices[0].Name);

        await vm.RevokeDeviceCommand.ExecuteAsync(vm.Devices[0]);
        Assert.Contains(world.Dialogs.Confirms, c => c.Contains("Test phone"));
        Assert.Empty(vm.Devices);
        await ScreenWorld.UntilAsync(() => !vm.IsSharing);
        Assert.True(vm.IsListening); // only the session ends
    }

    [Fact]
    public async Task Rename_changes_the_listed_name()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        world.Dialogs.ApprovalAnswer = Approval.AlwaysAllow;
        await world.ConnectAsync(new ScreenCredentials("ali", "rahsia123", null));
        await ScreenWorld.UntilAsync(() => vm.Devices.Count == 1);
        world.Dialogs.PromptAnswer = "Ali's\u0007 tablet";
        await vm.RenameDeviceCommand.ExecuteAsync(vm.Devices[0]);
        Assert.Equal("Ali's tablet", vm.Devices[0].Name); // cleaned like any device name
    }

    [Fact]
    public async Task The_share_code_never_reaches_settings_or_the_log()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        vm.NewCodeCommand.Execute(null);
        var code = vm.ShareCode!;
        Assert.Matches("^[0-9]{6}$", code);

        await world.ConnectAsync(new ScreenCredentials(null, null, code));
        await ScreenWorld.UntilAsync(() => vm.IsSharing);
        world.Ticker.Fire();
        Assert.Null(vm.ShareCode); // single use: gone once used

        vm.NewCodeCommand.Execute(null);
        var second = vm.ShareCode!;
        vm.Mode = ScreenMode.Off;
        await ScreenWorld.UntilAsync(() => !vm.IsListening);
        var written = string.Join("\n", world.SavedJson); // everything the page ever handed to the settings file
        foreach (var c in new[] { code, second })
        {
            Assert.DoesNotContain(c, written);
            Assert.DoesNotContain(world.Log.Lines, l => l.Contains(c));
            Assert.DoesNotContain(vm.Activity, l => l.Contains(c));
        }
        Assert.Contains(world.Log.Lines, l => l.Contains("is viewing your screen"));
    }

    [Fact]
    public async Task The_share_code_counts_down_and_expires()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-16T10:00:00Z"));
        await using var world = new ScreenWorld(time);
        var vm = world.Vm;
        vm.NewCodeCommand.Execute(null);
        Assert.Null(vm.ShareCode); // no code while sharing is off: nobody could use it
        Assert.False(vm.NewCodeCommand.CanExecute(null));
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        Assert.True(vm.NewCodeCommand.CanExecute(null));
        vm.NewCodeCommand.Execute(null);
        Assert.NotNull(vm.ShareCode);
        Assert.Equal("5:00", vm.CodeTimeLeft);
        time.Advance(TimeSpan.FromSeconds(61));
        world.Ticker.Fire();
        Assert.Equal("3:59", vm.CodeTimeLeft);
        time.Advance(TimeSpan.FromMinutes(4));
        world.Ticker.Fire();
        Assert.Null(vm.ShareCode);
        Assert.Equal("", vm.CodeTimeLeft);

        vm.NewCodeCommand.Execute(null);
        vm.CancelCodeCommand.Execute(null);
        Assert.Null(vm.ShareCode);

        vm.NewCodeCommand.Execute(null);
        vm.Mode = ScreenMode.Off; // turning sharing off cancels the code too
        Assert.Null(vm.ShareCode);
        await ScreenWorld.UntilAsync(() => !vm.IsListening);
    }

    [Fact]
    public async Task The_monitor_choice_is_saved()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        Assert.Equal(["All monitors", "Monitor 1 — 1920×1080", "Monitor 2 — 2560×1440"], vm.MonitorChoices);
        Assert.Equal(0, vm.SelectedMonitor);
        vm.SelectedMonitor = 2;
        Assert.Equal(1, world.Settings.Screen.MonitorIndex);
        vm.SelectedMonitor = 0;
        Assert.Null(world.Settings.Screen.MonitorIndex);
    }

    [Fact]
    public async Task The_port_is_saved_and_the_ftp_port_shown_beside_it()
    {
        await using var world = new ScreenWorld();
        Assert.Equal(2122, world.Vm.Port);
        Assert.Equal(2121, world.Vm.FtpPort);
        world.Vm.Port = 2200;
        Assert.Equal(2200, world.Settings.Screen.Port);
    }

    [Fact]
    public async Task Without_screen_capture_it_stays_off_and_says_why()
    {
        await using var world = new ScreenWorld(supported: false);
        Assert.False(world.Vm.IsSupported);
        world.Vm.Mode = ScreenMode.AskEveryTime;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(world.Vm.IsListening);
        Assert.Equal(ScreenMode.Off, world.Vm.Mode);
        Assert.NotNull(world.Vm.Error);
    }

    [Fact]
    public void The_approval_prompt_counts_down_and_a_timeout_is_deny()
    {
        var prompt = new ApprovalPromptViewModel(new ScreenApprovalRequest("Ali's phone", "Ali's phone", "password", "ali", IPAddress.Parse("192.168.1.20"), false));
        var expired = 0;
        prompt.Expired += () => expired++;
        Assert.Equal(30, prompt.SecondsLeft);
        for (var i = 0; i < 29; i++) prompt.Tick();
        Assert.Equal(1, prompt.SecondsLeft);
        Assert.Equal(0, expired);
        prompt.Tick();
        prompt.Tick();
        Assert.Equal(0, prompt.SecondsLeft);
        Assert.Equal(1, expired);
        Assert.Contains("30", new ApprovalPromptViewModel(new ScreenApprovalRequest("x", "x", "password", null, IPAddress.Parse("127.0.0.1"), false)).CountdownText);
    }

    [Fact]
    public void The_approval_prompt_shows_the_saved_name_and_how_it_signed_in()
    {
        var ip = IPAddress.Parse("192.168.1.20");
        // A paired device: the host's own saved name leads, and its key is the sign-in.
        var paired = new ApprovalPromptViewModel(new ScreenApprovalRequest("Attacker's laptop", "Ali's phone", "key", null, ip, false));
        Assert.Equal("Ali's phone", paired.Device);
        Assert.Equal("Signed in with its paired device key.", paired.SignInText);
        Assert.Equal("It calls itself \u201cAttacker's laptop\u201d.", paired.Note);

        // The same name as saved: no note.
        var same = new ApprovalPromptViewModel(new ScreenApprovalRequest("Ali's phone", "Ali's phone", "key", null, ip, false));
        Assert.False(same.HasNote);

        // An unknown device signing in with a Ferry user.
        var password = new ApprovalPromptViewModel(new ScreenApprovalRequest("Front desk PC", null, "password", "ali", ip, false));
        Assert.Equal("Front desk PC", password.Device);
        Assert.Equal("Signed in with the Ferry user \u201cali\u201d and its password.", password.SignInText);
        Assert.StartsWith("Not a paired device", password.Note);

        // A share code.
        var code = new ApprovalPromptViewModel(new ScreenApprovalRequest("Guest", null, "code", null, ip, false));
        Assert.Equal("Signed in with a one-time share code.", code.SignInText);
    }

    [Theory]
    [InlineData(FAContentDialogResult.Primary, false, Approval.AllowOnce)]
    [InlineData(FAContentDialogResult.Secondary, false, Approval.AlwaysAllow)]
    [InlineData(FAContentDialogResult.None, false, Approval.Deny)]
    [InlineData(FAContentDialogResult.Primary, true, Approval.Deny)]
    [InlineData(FAContentDialogResult.Secondary, true, Approval.Deny)]
    public void Dialog_results_map_to_approval(FAContentDialogResult result, bool timedOut, Approval expected) =>
        Assert.Equal(expected, DialogService.ToApproval(result, timedOut));

    [AvaloniaFact]
    public async Task The_tray_item_shows_only_while_sharing()
    {
        await using var world = new ScreenWorld();
        var item = App.CreateStopSharingItem(world.Vm);
        Assert.Equal("Stop screen sharing", item.Header);
        Assert.False(item.IsVisible);
        world.Vm.IsSharing = true;
        Assert.True(item.IsVisible);
        world.Vm.IsSharing = false;
        Assert.False(item.IsVisible);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task While_someone_watches_an_always_on_top_notice_and_the_tray_say_who()
    {
        await using var world = new ScreenWorld();
        var tips = new List<string?>();
        using var indicator = App.CreateSharingIndicator(world.Vm, tips.Add);
        Assert.Null(indicator.Banner);

        world.Vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => world.Vm.IsListening);
        await world.ConnectAsync(new ScreenCredentials("ali", "rahsia123", null), "Borrowed laptop");
        await UntilUiAsync(() => indicator.Banner is { IsVisible: true });
        var banner = indicator.Banner!;
        Assert.True(banner.Topmost); // seen even when Ferry is hidden in the tray
        Assert.Contains(banner.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Borrowed laptop is viewing your screen");
        Assert.Equal("Ferry — Borrowed laptop is viewing your screen", tips[^1]);

        var stop = banner.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BannerStopButton");
        stop.Command!.Execute(null);
        await UntilUiAsync(() => indicator.Banner == null);
        Assert.Null(tips[^1]); // back to the normal tray text
    }

    private static async Task UntilUiAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
