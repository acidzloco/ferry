using System.Net;
using System.Net.Sockets;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Server;

namespace Ferry.App.Tests;

public sealed class ServerFixture : IAsyncDisposable
{
    private static int _nextPassive = 47000;
    public TempDir Dir { get; } = new();
    public TempDir Share { get; } = new();
    public AppSettings Settings { get; } = new();
    public int Saves { get; private set; }
    public RecordingDispatcher Ui { get; } = new();
    public FakeDialogs Dialogs { get; } = new();
    public ServerViewModel Vm { get; }

    public ServerFixture()
    {
        var first = Interlocked.Add(ref _nextPassive, 100);
        Settings.Server.Port = 0;
        Settings.Server.PassiveFirst = first;
        Settings.Server.PassiveLast = first + 99;
        var paths = new AppPaths(Dir.Path);
        Vm = new ServerViewModel(paths, () => Settings, _ => Saves++, new UserStore(paths.Users), Ui, Dialogs)
        {
            ConfigureOptions = o => o.BindAddress = IPAddress.Loopback,
        };
    }

    public async Task<IRemoteFileSystem> LoginAsync(string user = "ali", string pass = "rahsia123")
    {
        var r = RemoteFactory.Create(new ConnectionProfile("127.0.0.1", Vm.ActualPort, Protocol.Ftp, user, pass), NeverTrust.Instance);
        await r.ConnectAsync(CancellationToken.None);
        return r;
    }

    public async Task UntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            Ui.RunAll();
            if (done()) return;
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Vm.DisposeAsync();
        Dir.Dispose();
        Share.Dispose();
    }
}

public class ServerViewModelTests
{
    [Fact]
    public async Task Changes_in_shared_folders_are_recorded_in_the_logs_folder()
    {
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        await f.Vm.StartCommand.ExecuteAsync(null);
        await using (var r = await f.LoginAsync()) await r.CreateDirectoryAsync("/baru", CancellationToken.None);
        var log = File.ReadAllText(Path.Combine(new AppPaths(f.Dir.Path).Logs, "server-writes.log"));
        Assert.Contains("\tali\t", log);
        Assert.Contains("\tMKD\t/baru", log);
        await f.Vm.StopCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task Each_user_row_shows_how_much_their_folder_holds()
    {
        await using var f = new ServerFixture();
        File.WriteAllBytes(Path.Combine(f.Share.Path, "game.pkg"), new byte[3 * 1024 * 1024]);
        File.WriteAllBytes(Path.Combine(f.Share.Path, "save.dat"), new byte[1024]);
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        await f.UntilAsync(() => f.Vm.Users.Single().Used != "");
        Assert.Equal("3.0 MB · 2 files", f.Vm.Users.Single().Used);
    }

    [Fact]
    public async Task A_folder_that_would_expose_the_PC_is_refused_with_the_reason()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", Path.GetPathRoot(Environment.SystemDirectory)!, false);
        Assert.Contains("whole drive", f.Vm.Error);
        Assert.Contains("FerryShare", f.Vm.Error);
        Assert.DoesNotContain("Parameter", f.Vm.Error);
        Assert.Empty(f.Vm.Users);
    }

    [Fact]
    public async Task Start_and_login_as_added_user()
    {
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        File.WriteAllText(Path.Combine(f.Share.Path, "shared.txt"), "x");
        Assert.Single(f.Vm.Users);

        await f.Vm.StartCommand.ExecuteAsync(null);
        Assert.True(f.Vm.IsRunning);
        Assert.Contains($"{f.Vm.ActualPort}", f.Vm.StatusText);
        Assert.False(string.IsNullOrEmpty(f.Vm.Fingerprint));

        await using var r = await f.LoginAsync();
        Assert.Contains(await r.ListAsync("/", CancellationToken.None), e => e.Name == "shared.txt");

        await f.Vm.StopCommand.ExecuteAsync(null);
        Assert.False(f.Vm.IsRunning);
        Assert.Equal("Stopped", f.Vm.StatusText);
    }

    [Fact]
    public async Task Start_with_no_users_is_refused()
    {
        await using var f = new ServerFixture();
        await f.Vm.StartCommand.ExecuteAsync(null);
        Assert.False(f.Vm.IsRunning);
        Assert.Equal("Add a user first", f.Vm.Error);
    }

    [Fact]
    public async Task Port_in_use_is_an_error_not_a_crash()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        try
        {
            await using var f = new ServerFixture();
            f.Settings.Server.Port = ((IPEndPoint)blocker.LocalEndpoint).Port;
            await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
            await f.Vm.StartCommand.ExecuteAsync(null);
            Assert.False(f.Vm.IsRunning);
            Assert.Contains("in use", f.Vm.Error);
        }
        finally
        {
            blocker.Stop();
        }
    }

    [Fact]
    public async Task Activity_goes_through_dispatcher()
    {
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        await f.Vm.StartCommand.ExecuteAsync(null);
        Assert.Empty(f.Vm.Activity);
        Assert.True(f.Ui.Pending > 0);
        f.Ui.RunAll();
        Assert.Contains(f.Vm.Activity, a => a.Contains("Server started"));
    }

    [Fact]
    public async Task Sessions_show_and_kick_removes()
    {
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        await f.Vm.StartCommand.ExecuteAsync(null);
        await using var r = await f.LoginAsync();
        await f.UntilAsync(() => f.Vm.Sessions.Any(s => s.User == "ali"));

        f.Vm.KickCommand.Execute(f.Vm.Sessions.Single());
        await f.UntilAsync(() => f.Vm.Sessions.Count == 0);
    }

    [Fact]
    public async Task Tls_off_shows_warning_and_settings_save()
    {
        await using var f = new ServerFixture();
        Assert.Null(f.Vm.Warning);
        f.Vm.RequireTlsForNonLan = false;
        Assert.Contains("unsafe", f.Vm.Warning);
        Assert.False(f.Settings.Server.RequireTlsForNonLan);
        Assert.True(f.Saves > 0);
        f.Vm.RequireTlsForNonLan = true;
        Assert.Null(f.Vm.Warning);
    }

    [Fact]
    public async Task Changing_settings_while_running_asks_for_restart()
    {
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        await f.Vm.StartCommand.ExecuteAsync(null);
        Assert.False(f.Vm.RestartNeeded);
        f.Vm.PassiveAddress = "203.0.113.9";
        Assert.True(f.Vm.RestartNeeded);
        Assert.Equal("203.0.113.9", f.Settings.Server.PassiveAddress);
    }

    [Fact]
    public void Activity_capped_at_500_newest_first()
    {
        var f = new ServerFixture();
        for (var i = 0; i < 600; i++) f.Vm.AddActivity($"line {i}");
        Assert.Equal(500, f.Vm.Activity.Count);
        Assert.EndsWith("line 599", f.Vm.Activity[0]);
    }

    [Fact]
    public async Task Remove_user_asks_first()
    {
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        f.Dialogs.ConfirmAnswer = false;
        await f.Vm.RemoveUserCommand.ExecuteAsync(f.Vm.Users.Single().User);
        Assert.Single(f.Vm.Users);
        f.Dialogs.ConfirmAnswer = true;
        await f.Vm.RemoveUserCommand.ExecuteAsync(f.Vm.Users.Single().User);
        Assert.Empty(f.Vm.Users);
    }

    [Theory]
    [InlineData(70000, 40000, 40100)]
    [InlineData(2121, 40100, 40000)]
    [InlineData(2121, 80, 90)]
    [InlineData(2121, 40000, 70000)]
    public async Task Bad_port_settings_are_an_error_not_a_crash(int port, int first, int last)
    {
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        f.Settings.Server.Port = port;
        f.Settings.Server.PassiveFirst = first;
        f.Settings.Server.PassiveLast = last;
        await f.Vm.StartCommand.ExecuteAsync(null);
        Assert.False(f.Vm.IsRunning);
        Assert.NotNull(f.Vm.Error);
    }

    [Fact]
    public async Task Unreadable_certificate_is_an_error_not_a_crash()
    {
        await using var f = new ServerFixture();
        await f.Vm.AddUserAsync("ali", "rahsia123", f.Share.Path, false);
        File.WriteAllText(Path.Combine(f.Dir.Path, "server.pfx"), "not a certificate");
        await f.Vm.StartCommand.ExecuteAsync(null);
        Assert.False(f.Vm.IsRunning);
        Assert.Contains("certificate", f.Vm.Error);
    }

    [Fact]
    public async Task Tls_warning_shows_at_startup_when_saved_off()
    {
        var f = new ServerFixture();
        await f.DisposeAsync();
        var s = new AppSettings();
        s.Server.RequireTlsForNonLan = false;
        using var dir = new TempDir();
        var vm = new ServerViewModel(new AppPaths(dir.Path), () => s, _ => { }, new UserStore(dir.Combine("u.json")), new RecordingDispatcher(), new FakeDialogs());
        Assert.Contains("unsafe", vm.Warning);
    }

    private sealed class FakeStartup : IStartupRegistration
    {
        public List<bool> Applied { get; } = [];
        public bool IsRegistered => Applied.LastOrDefault();
        public void Apply(bool enabled) => Applied.Add(enabled);
    }

    [Fact]
    public void Toggling_start_with_windows_saves_and_applies()
    {
        var startup = new FakeStartup();
        var settings = new AppSettings();
        var saves = 0;
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var vm = new ServerViewModel(paths, () => settings, _ => saves++, new UserStore(paths.Users), new RecordingDispatcher(), new FakeDialogs(), startup);
        Assert.False(vm.StartWithWindows);
        Assert.True(vm.CloseToTray);

        vm.StartWithWindows = true;
        Assert.True(settings.StartWithWindows);
        Assert.Equal([true], startup.Applied);
        vm.CloseToTray = false;
        Assert.False(settings.CloseToTray);
        Assert.Equal(2, saves);
        Assert.False(vm.RestartNeeded);
    }

    [Fact]
    public void Registry_failure_is_an_error_and_unticks()
    {
        var settings = new AppSettings();
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var vm = new ServerViewModel(paths, () => settings, _ => { }, new UserStore(paths.Users), new RecordingDispatcher(), new FakeDialogs(), new ThrowingStartup());
        vm.StartWithWindows = true;
        Assert.False(vm.StartWithWindows);
        Assert.False(settings.StartWithWindows);
        Assert.Contains("Start with Windows", vm.Error);
    }

    private sealed class ThrowingStartup : IStartupRegistration
    {
        public bool IsRegistered => false;
        public void Apply(bool enabled) => throw new UnauthorizedAccessException("blocked by policy");
    }

    [Fact]
    public void Failed_untick_keeps_box_and_setting_in_step()
    {
        var settings = new AppSettings { StartWithWindows = true };
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var vm = new ServerViewModel(paths, () => settings, _ => { }, new UserStore(paths.Users), new RecordingDispatcher(), new FakeDialogs(), new ThrowingStartup());
        Assert.True(vm.StartWithWindows);
        vm.StartWithWindows = false;
        Assert.True(vm.StartWithWindows);
        Assert.True(settings.StartWithWindows);
        Assert.Contains("Start with Windows", vm.Error);
    }

    [Fact]
    public async Task Server_uses_the_platform_network_trust()
    {
        var trust = new Ferry.Core.Server.NetworkTrust(new Ferry.Core.Server.SystemAdapterLookup(null));
        var settings = new AppSettings();
        settings.Server.Port = 0;
        using var dir = new TempDir();
        using var share = new TempDir();
        var paths = new AppPaths(dir.Path);
        Ferry.Core.Server.FtpServerOptions? seen = null;
        var vm = new ServerViewModel(paths, () => settings, _ => { }, new UserStore(paths.Users), new RecordingDispatcher(), new FakeDialogs(), trust: trust)
        {
            ConfigureOptions = o => { o.BindAddress = IPAddress.Loopback; seen = o; },
        };
        await vm.AddUserAsync("ali", "rahsia123", share.Path, false);
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Same(trust, seen!.Trust);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Editing_a_user_name_renames_instead_of_adding()
    {
        using var dir = new TempDir();
        using var share = new TempDir();
        var dialogs = new FakeDialogs();
        var vm = new ServerViewModel(new AppPaths(dir.Path), () => new AppSettings(), _ => { }, new UserStore(dir.Combine("u.json")), new RecordingDispatcher(), dialogs);
        await vm.AddUserAsync("ali", "lama123", share.Path, false);
        dialogs.UserAnswer = new UserEdit("abu", "baru123", share.Path, false);
        await vm.EditUserCommand.ExecuteAsync(vm.Users.Single().User);
        Assert.Equal("abu", Assert.Single(vm.Users).Name);

        await vm.AddUserAsync("ali", "x1", share.Path, false);
        dialogs.UserAnswer = new UserEdit("abu", "y1", share.Path, false);
        await vm.EditUserCommand.ExecuteAsync(vm.Users.Single(u => u.Name == "ali").User);
        Assert.NotNull(vm.Error);
        Assert.Equal(2, vm.Users.Count);
    }
}
