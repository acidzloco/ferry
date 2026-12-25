using System.Net;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

public sealed class FakeLauncher : IAppLauncher
{
    public Dictionary<LaunchApp, string> Installed { get; } = [];
    public List<string> Launched { get; } = [];
    public string? Find(LaunchApp app) => Installed.GetValueOrDefault(app);
    public void Launch(string path) => Launched.Add(path);
}

public class OverviewViewModelTests
{
    internal sealed class World : IDisposable
    {
        public TempDir Dir { get; } = new();
        public AppSettings Settings { get; } = new();
        public SiteStore Store { get; }
        public FakeLauncher Launcher { get; } = new();
        public List<ScreenViewerTarget> Viewed { get; } = [];
        public MainViewModel Main { get; }
        public OverviewViewModel Overview => Main.Overview!;
        public PushHub? Push { get; }

        public int Saves { get; private set; }
        public List<(Guid Site, IReadOnlyList<string> Paths)> Sent { get; } = [];
        public SendResult SendAnswer { get; set; } = new(true, null, 1);
        public ManualTicker Ticker { get; } = new();
        public Microsoft.Extensions.Time.Testing.FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);
        public LastScreens Screens { get; }
        public OverviewMapStore MapStore { get; private set; } = null!;
        public FakeDialogs Dialogs { get; } = new();
        /// <summary>Addresses that answer the "is it there" check (no network in tests).</summary>
        public HashSet<string> Alive { get; } = [];

        public World(Action<SiteStore>? seed = null, bool withBrowse = true, bool withPush = false, Action<AppSettings>? prepare = null)
        {
            prepare?.Invoke(Settings);
            var paths = new AppPaths(Dir.Path);
            Store = new SiteStore(paths.Sites, new InMemorySecretStore());
            seed?.Invoke(Store);
            Screens = new LastScreens(Clock, Store);
            if (withPush) Push = new PushHub(Store, new Ferry.Core.Push.SiteLeaseRegistry(), paths, Store.Resolve,
                new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
            var dialogs = Dialogs;
            var users = new UserStore(paths.Users);
            var ui = new RecordingDispatcher();
            Main = new MainViewModel(
                withBrowse ? new BrowseViewModel(Store, dialogs, new ManualTicker(), () => Settings) : null,
                new ServerViewModel(paths, () => Settings, _ => { }, users, ui, dialogs),
                new SitesViewModel(Store, dialogs, (target, _, _, _) => Viewed.Add(target)),
                new SettingsViewModel(() => Settings, _ => { }, _ => { }),
                new RemoteScreenViewModel(paths, () => Settings, _ => { }, users, ui, dialogs, NullLog.Instance,
                    () => new FakeScreenSource(), () => ["Monitor 1 — 1920×1080"]),
                overview: m => new OverviewViewModel(m, Launcher,
                    new MachineInfo("RIG-4090", "Windows 11", "NVIDIA GeForce RTX 4090", "100.101.102.103", "192.168.1.122"),
                    settings: () => Settings, save: _ => Saves++, ticker: Ticker,
                    probe: (host, _, _) => Task.FromResult(Alive.Contains(host)),
                    send: (id, paths, _) => { Sent.Add((id, paths)); return Task.FromResult(SendAnswer); },
                    time: Clock, lastScreens: Screens, mapStore: MapStore = new OverviewMapStore(paths), dialogs: dialogs),
                Push);
        }

        public DeviceCardViewModel Card(string name) => Overview.Devices.Single(d => d.Name == name);

        public void Dispose()
        {
            // Off the UI thread: its awaits would wait for the thread that is blocked here (always the full 30 s).
            if (Push != null) Task.Run(() => Push.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(30));
            Dir.Dispose();
        }
    }

    internal static void SeedThree(SiteStore s)
    {
        s.Save("Rig", new ConnectionProfile("192.168.1.31", 2121, Protocol.FtpsExplicit, "ali"), kind: SiteKind.PC);
        s.Save("PS5", new ConnectionProfile("192.168.1.40", 2121, Protocol.Ftp, "anonymous"), kind: SiteKind.PS5);
        s.Save("Phone", new ConnectionProfile("192.168.1.77", 2221, Protocol.Ftp, "u"), kind: SiteKind.Phone);
    }

    [Fact]
    public void Overview_is_the_first_and_default_page()
    {
        using var w = new World();
        Assert.Equal(["overview", "browse", "server", "screen", "sites", "shipyard", "logbook", "settings"], w.Main.Pages.Select(p => p.Key));
        Assert.Equal("overview", w.Main.SelectedPage.Key);
        Assert.Same(w.Main.Overview, w.Main.PageViewModel("overview"));
        Assert.Equal("server", w.Main.Page("server").Key);
    }

    [Fact]
    public void This_pc_shows_the_machine_and_honest_server_and_screen_state()
    {
        using var w = new World();
        var pc = w.Overview.ThisPc;
        Assert.Equal("RIG-4090", pc.Name);
        Assert.Equal("Windows 11 · NVIDIA GeForce RTX 4090", pc.Description);
        Assert.Equal("Tailscale 100.101.102.103", pc.Address);
        Assert.Equal("Server off", pc.ServerText);
        Assert.Equal("Remote screen off", pc.ScreenText);
    }

    [Fact]
    public void Address_follows_network_changes()
    {
        using var w = new World();
        var pc = w.Overview.ThisPc;
        var changed = new List<string?>();
        pc.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        pc.SetAddresses(null, "10.0.0.7"); // Tailscale went down, Wi-Fi came up
        Assert.Equal("LAN 10.0.0.7", pc.Address);
        Assert.Contains(changed, n => string.IsNullOrEmpty(n) || n == nameof(pc.Address));

        pc.SetAddresses(null, null);
        Assert.Equal("No network", pc.Address);
        Assert.Equal("RIG-4090", pc.Name); // the rest of the machine stays
    }

    [Fact]
    public void Each_saved_site_is_a_device_card_with_its_kind()
    {
        using var w = new World(SeedThree);
        Assert.Equal(w.Main.Sites!.Sites.Select(r => r.Name), w.Overview.Devices.Select(d => d.Name)); // same order as the Sites page
        Assert.Equal(3, w.Overview.Devices.Count);
        Assert.Equal(SiteKind.PS5, w.Card("PS5").Kind);
        Assert.Equal("192.168.1.40:2121", w.Card("PS5").Address);
        Assert.Equal("FTP", w.Card("PS5").Subtitle);
        Assert.All(w.Overview.Devices, d => Assert.Equal("Saved · not connected", d.StatusText));
        Assert.All(w.Overview.Devices, d => Assert.False(d.IsOnline));
        Assert.True(w.Overview.HasDevices);
    }

    [Fact]
    public async Task Devices_that_answer_are_in_the_row_and_the_rest_one_click_away()
    {
        using var w = new World(SeedThree);
        w.Alive.Add("192.168.1.31");
        await w.Overview.DevicePresence.CheckNowAsync();
        Assert.Equal(["Rig", "Phone", "PS5"], w.Overview.Shown.Select(d => d.Name));
        Assert.Equal("Connected", w.Card("Rig").StatusText);
        Assert.True(w.Overview.Map.Scene.Ports.Single(p => p.Name == "Rig").IsOnline);
        Assert.Equal("2 not connected ▾", w.Overview.NotConnectedText);
        w.Overview.ToggleNotConnectedCommand.Execute(null);
        Assert.Equal("2 not connected ▸", w.Overview.NotConnectedText);
        Assert.Equal(["Rig"], w.Overview.Shown.Select(d => d.Name));
        w.Overview.ToggleNotConnectedCommand.Execute(null);
        Assert.Equal(3, w.Overview.Shown.Count);
        Assert.Equal("Rig", w.Overview.Shown[0].Name);
        w.Alive.Clear();
        await w.Overview.DevicePresence.CheckNowAsync();
        await w.Overview.DevicePresence.CheckNowAsync();
        Assert.Equal("Not answering", w.Card("Rig").StatusText);
        Assert.Equal("Saved · not connected", w.Card("PS5").StatusText); // never probed
    }

    [Fact]
    public void Opening_a_device_shows_its_screen_or_its_files()
    {
        using var w = new World(SeedThree, withBrowse: false);
        var asked = new List<Site>();
        w.Main.Sites!.ConnectRequested += asked.Add;
        w.Card("Rig").OpenCommand.Execute(null);
        Assert.Equal("192.168.1.31", Assert.Single(w.Viewed).Host);
        Assert.Empty(asked);
        w.Card("PS5").OpenCommand.Execute(null);
        Assert.Equal("PS5", Assert.Single(asked).Name);
    }

    [Fact]
    public void Sites_added_later_show_up()
    {
        using var w = new World();
        Assert.False(w.Overview.HasDevices);
        w.Store.Save("Laptop", new ConnectionProfile("192.168.1.150", 2121, Protocol.Ftp, "u"));
        w.Main.Sites!.Reload();
        Assert.Equal("Laptop", Assert.Single(w.Overview.Devices).Name);
        Assert.True(w.Overview.HasDevices);
    }

    [Fact]
    public void View_screen_only_on_kinds_that_host_a_screen()
    {
        using var w = new World(SeedThree);
        Assert.True(w.Card("Rig").CanViewScreen);
        Assert.False(w.Card("PS5").CanViewScreen);
        Assert.True(w.Card("Phone").CanViewScreen); // a phone can share its screen since 0.13
        w.Overview.ViewScreenCommand.Execute(w.Card("Rig"));
        Assert.Equal("192.168.1.31", Assert.Single(w.Viewed).Host);
    }

    [Fact]
    public void Play_is_disabled_with_a_reason_when_the_app_is_missing()
    {
        using var w = new World(SeedThree);
        Assert.False(w.Card("Rig").CanPlay);
        Assert.Equal("Moonlight is not installed", w.Card("Rig").PlayTooltip);
        Assert.False(w.Card("PS5").CanPlay);
        Assert.Equal("chiaki-ng, Orbit Play, PXPlay or PS Remote Play is not installed", w.Card("PS5").PlayTooltip);
        Assert.False(w.Card("Phone").HasPlay);
    }

    [Fact]
    public void Play_launches_the_installed_app()
    {
        using var w = new World(SeedThree);
        w.Launcher.Installed[LaunchApp.Moonlight] = @"C:\Apps\Moonlight.exe";
        w.Launcher.Installed[LaunchApp.PsRemotePlay] = @"C:\Apps\RemotePlay.exe";
        w.Overview.Refresh();
        Assert.True(w.Card("Rig").CanPlay);
        Assert.Equal("Play with Moonlight", w.Card("Rig").PlayTooltip);
        w.Overview.PlayCommand.Execute(w.Card("Rig"));
        w.Overview.PlayCommand.Execute(w.Card("PS5")); // chiaki-ng missing: PS Remote Play
        Assert.Equal([@"C:\Apps\Moonlight.exe", @"C:\Apps\RemotePlay.exe"], w.Launcher.Launched);

        w.Launcher.Installed[LaunchApp.ChiakiNg] = @"C:\Apps\chiaki.exe"; // preferred when both are there
        w.Overview.Refresh();
        w.Overview.PlayCommand.Execute(w.Card("PS5"));
        Assert.Equal(@"C:\Apps\chiaki.exe", w.Launcher.Launched[^1]);
    }

    [Fact]
    public void Files_opens_browse_for_that_site()
    {
        using var w = new World(SeedThree, withBrowse: false);
        var asked = new List<Site>();
        w.Main.Sites!.ConnectRequested += asked.Add;
        w.Overview.FilesCommand.Execute(w.Card("PS5"));
        Assert.Equal("PS5", Assert.Single(asked).Name);
        Assert.Equal("browse", w.Main.SelectedPage.Key);
    }

    [Fact]
    public async Task A_site_browse_is_connected_to_shows_connected()
    {
        await using var server = await LocalServer.StartAsync();
        using var w = new World(s => s.Save("Local", new ConnectionProfile("127.0.0.1", server.Port, Protocol.Ftp, LocalServer.User, LocalServer.Pass)));
        var browse = w.Main.Browse!;
        await using var _c = browse.Connection;
        await browse.ConnectSiteAsync(w.Store.Sites.Single());
        Assert.True(browse.Connection.IsConnected, browse.Error);
        Assert.Equal("Connected", w.Card("Local").StatusText);
        Assert.True(w.Card("Local").IsOnline);
        await browse.DisconnectCommand.ExecuteAsync(null);
        Assert.Equal("Saved · not connected", w.Card("Local").StatusText);
    }

    [Fact]
    public void Header_buttons_go_where_they_say()
    {
        using var w = new World();
        w.Overview.OpenScreenPageCommand.Execute(null);
        Assert.Equal("screen", w.Main.SelectedPage.Key);
        w.Overview.OpenSettingsCommand.Execute(null);
        Assert.Equal("settings", w.Main.SelectedPage.Key);
        w.Overview.OpenBrowseCommand.Execute(null);
        Assert.Equal("browse", w.Main.SelectedPage.Key);
    }

    [Fact]
    public void Addresses_prefer_tailscale_then_a_private_lan_address()
    {
        var all = new[] { IPAddress.Parse("127.0.0.1"), IPAddress.Parse("172.22.48.1"), IPAddress.Parse("192.168.1.31"),
            IPAddress.Parse("100.101.102.103"), IPAddress.Parse("fe80::1") };
        Assert.Equal(("100.101.102.103", "192.168.1.31"), MachineInfo.PickAddresses(all)); // 172.x is usually Hyper-V/WSL
        Assert.Equal((null, "192.168.1.31"), MachineInfo.PickAddresses([IPAddress.Parse("192.168.1.31"), IPAddress.Parse("8.8.8.8")]));
        Assert.Equal((null, null), MachineInfo.PickAddresses([IPAddress.Loopback]));
    }

    [Fact]
    public void Pc_card_shows_rustdesk_and_ps5_card_falls_back_to_pxplay()
    {
        using var w = new World(SeedThree);
        w.Launcher.Installed[LaunchApp.RustDesk] = @"C:\Program Files\RustDesk\rustdesk.exe";
        w.Launcher.Installed[LaunchApp.PxPlay] = @"C:\Program Files\PXPlay\PXPlay.exe";
        w.Overview.Refresh();

        var rig = w.Card("Rig");
        Assert.True(rig.HasRustDesk);
        w.Overview.LaunchRustDeskCommand.Execute(rig);
        Assert.Equal([@"C:\Program Files\RustDesk\rustdesk.exe"], w.Launcher.Launched);

        var ps5 = w.Card("PS5");
        Assert.Equal(LaunchApp.PxPlay, ps5.PlayApp);
        Assert.Equal("Play with PXPlay", ps5.PlayTooltip);
        w.Overview.PlayCommand.Execute(ps5);
        Assert.Contains(@"C:\Program Files\PXPlay\PXPlay.exe", w.Launcher.Launched);
    }

    [Fact]
    public void Auto_never_picks_orbit_play_while_chiaki_ng_is_installed()
    {
        using var w = new World(SeedThree);
        w.Launcher.Installed[LaunchApp.ChiakiNg] = @"C:\Program Files\chiaki-ng\chiaki.exe";
        w.Launcher.Installed[LaunchApp.OrbitPlay] = @"C:\Apps\OrbitPlay.exe";
        w.Overview.Refresh();
        var ps5 = w.Card("PS5");
        Assert.Equal(LaunchApp.ChiakiNg, ps5.PlayApp);
        Assert.Equal("Play with chiaki-ng", ps5.PlayTooltip);
        w.Overview.PlayCommand.Execute(ps5);
        Assert.Equal([@"C:\Program Files\chiaki-ng\chiaki.exe"], w.Launcher.Launched);
    }

    [Fact]
    public void Auto_uses_orbit_play_when_it_is_the_only_client_installed()
    {
        using var w = new World(SeedThree);
        w.Launcher.Installed[LaunchApp.OrbitPlay] = @"C:\Apps\OrbitPlay.exe";
        w.Overview.Refresh();
        var ps5 = w.Card("PS5");
        Assert.Equal(LaunchApp.OrbitPlay, ps5.PlayApp);
        Assert.Equal("Play with Orbit Play", ps5.PlayTooltip);
        Assert.False(ps5.HasPlayMenu); // one installed: no menu
        w.Overview.PlayCommand.Execute(ps5);
        Assert.Equal([@"C:\Apps\OrbitPlay.exe"], w.Launcher.Launched);
    }

    [Fact]
    public void Play_menu_lists_only_installed_ps5_apps_with_the_current_one_marked()
    {
        using var w = new World(SeedThree);
        w.Launcher.Installed[LaunchApp.ChiakiNg] = @"C:\Apps\chiaki.exe";
        w.Launcher.Installed[LaunchApp.OrbitPlay] = @"C:\Apps\OrbitPlay.exe";
        w.Launcher.Installed[LaunchApp.PxPlay] = @"C:\Program Files\PXPlay\PXPlay.exe";
        w.Overview.Refresh();
        var ps5 = w.Card("PS5");
        Assert.True(ps5.HasPlayMenu);
        Assert.Equal(["✓ chiaki-ng", "Orbit Play", "PXPlay"], ps5.PlayOptions.Select(o => o.Text));
        Assert.Equal(@"C:\Program Files\PXPlay\PXPlay.exe", ps5.PlayOptions.Single(o => o.App == LaunchApp.PxPlay).Path);
    }

    [Fact]
    public void Choosing_a_launcher_saves_the_choice_and_launches_nothing()
    {
        using var w = new World(SeedThree);
        w.Launcher.Installed[LaunchApp.ChiakiNg] = @"C:\Apps\chiaki.exe";
        w.Launcher.Installed[LaunchApp.OrbitPlay] = @"C:\Apps\OrbitPlay.exe";
        w.Overview.Refresh();

        var orbit = w.Card("PS5").PlayOptions.Single(o => o.App == LaunchApp.OrbitPlay);
        orbit.ChooseCommand.Execute(null);
        Assert.Empty(w.Launcher.Launched); // picking only saves
        Assert.Equal(1, w.Saves);
        Assert.Equal(Ps5Launcher.OrbitPlay, w.Settings.Ps5PlayApp);

        var ps5 = w.Card("PS5");
        Assert.Equal(LaunchApp.OrbitPlay, ps5.PlayApp);
        Assert.Equal("Play with Orbit Play", ps5.PlayTooltip);
        Assert.Equal(["chiaki-ng", "✓ Orbit Play"], ps5.PlayOptions.Select(o => o.Text));
        w.Overview.PlayCommand.Execute(ps5);
        Assert.Equal([@"C:\Apps\OrbitPlay.exe"], w.Launcher.Launched);
    }

    [Fact]
    public void A_chosen_launcher_that_is_no_longer_installed_falls_back_to_auto()
    {
        using var w = new World(SeedThree, prepare: s => s.Ps5PlayApp = Ps5Launcher.OrbitPlay);
        w.Launcher.Installed[LaunchApp.ChiakiNg] = @"C:\Apps\chiaki.exe"; // Orbit Play gone
        w.Overview.Refresh();
        var ps5 = w.Card("PS5");
        Assert.Equal(LaunchApp.ChiakiNg, ps5.PlayApp);
        Assert.Equal("Play with chiaki-ng", ps5.PlayTooltip);
        w.Overview.PlayCommand.Execute(ps5);
        Assert.Equal([@"C:\Apps\chiaki.exe"], w.Launcher.Launched);

        w.Launcher.Installed.Remove(LaunchApp.ChiakiNg); // nothing installed now
        w.Overview.Refresh();
        Assert.False(w.Card("PS5").CanPlay);
        Assert.Equal("chiaki-ng, Orbit Play, PXPlay or PS Remote Play is not installed", w.Card("PS5").PlayTooltip);
    }

    [Fact]
    public void A_pc_card_has_no_launcher_menu()
    {
        using var w = new World(SeedThree);
        w.Launcher.Installed[LaunchApp.Moonlight] = @"C:\Apps\Moonlight.exe";
        w.Launcher.Installed[LaunchApp.OrbitPlay] = @"C:\Apps\OrbitPlay.exe";
        w.Overview.Refresh();
        Assert.False(w.Card("Rig").HasPlayMenu);
        Assert.Empty(w.Card("Rig").PlayOptions);
        Assert.False(w.Card("Phone").HasPlayMenu);
    }
}
