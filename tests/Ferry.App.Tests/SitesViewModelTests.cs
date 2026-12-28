using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

public class SitesViewModelTests
{
    private static (SitesViewModel Vm, SiteStore Store, FakeDialogs Dialogs, TempDir Dir) Setup()
    {
        var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var dialogs = new FakeDialogs();
        return (new SitesViewModel(store, dialogs), store, dialogs, dir);
    }

    [Fact]
    public async Task Edit_keeps_pin_unless_endpoint_changes()
    {
        var (vm, store, dialogs, dir) = Setup();
        using var _d = dir;
        store.Save("Rig", new ConnectionProfile("192.168.1.20", 2121, Protocol.FtpsExplicit, "ali", "pw", PinnedFingerprint: "AA:BB"));
        vm.Reload();

        dialogs.SiteEditor = e => { e.Name = "4090 Rig"; e.User = "abu"; return true; };
        await vm.EditCommand.ExecuteAsync(vm.Sites.Single());
        var site = store.Sites.Single();
        Assert.Equal("4090 Rig", site.Name);
        Assert.Equal("abu", site.ProfileWithoutSecret.User);
        Assert.Equal("AA:BB", site.ProfileWithoutSecret.PinnedFingerprint);
        Assert.Equal("pw", store.Resolve(site).Password);

        dialogs.SiteEditor = e => { e.Host = "192.168.1.21"; return true; };
        await vm.EditCommand.ExecuteAsync(vm.Sites.Single());
        Assert.Null(store.Sites.Single().ProfileWithoutSecret.PinnedFingerprint);
    }

    [Fact]
    public void Pin_dropped_when_port_or_protocol_changes()
    {
        var before = new ConnectionProfile("h", 21, Protocol.FtpsExplicit, "u", PinnedFingerprint: "AA");
        var e = SiteEditorViewModel.FromProfile("x", before, null);
        Assert.Equal("AA", e.ToProfile(before).PinnedFingerprint);
        e.Port = 2121;
        Assert.Null(e.ToProfile(before).PinnedFingerprint);
        e.Port = 21;
        e.Protocol = Protocol.FtpsImplicit;
        Assert.Null(e.ToProfile(before).PinnedFingerprint);
        Assert.Null(SiteEditorViewModel.New().ToProfile(null).PinnedFingerprint);
    }

    [Fact]
    public async Task Add_ps5_prefills_preset()
    {
        var (vm, store, dialogs, dir) = Setup();
        using var _d = dir;
        dialogs.SiteEditor = e => { e.Host = "192.168.1.50"; return true; };
        await vm.AddPs5Command.ExecuteAsync(null);
        var editor = dialogs.LastEditor!;
        Assert.Equal("PS5", editor.Name);
        Assert.Equal(2121, editor.Port);
        Assert.Equal(Protocol.Ftp, editor.Protocol);
        Assert.Equal("anonymous", editor.User);
        Assert.Equal("", editor.Password);
        Assert.Equal(1, editor.MaxConnections);
        Assert.Equal(SiteKind.PS5, editor.Kind);
        Assert.Equal(SiteKind.PS5, store.Sites.Single().Kind);

        var p = store.Sites.Single().ProfileWithoutSecret;
        Assert.Equal(("192.168.1.50", 2121, Protocol.Ftp, 1), (p.Host, p.Port, p.Protocol, p.MaxConnections));
        Assert.Single(vm.Sites);
    }

    [Theory]
    [InlineData("", 21, 2, false)]
    [InlineData("h", 0, 2, false)]
    [InlineData("h", 70000, 2, false)]
    [InlineData("h", 21, 0, false)]
    [InlineData("h", 21, 9, false)]
    [InlineData("h", 21, 2, true)]
    public void Validation(string host, int port, int max, bool valid)
    {
        var e = SiteEditorViewModel.New();
        e.Name = "x";
        e.Host = host;
        e.Port = port;
        e.MaxConnections = max;
        Assert.Equal(valid, e.IsValid);
    }

    [Fact]
    public async Task Cancelled_or_invalid_editor_saves_nothing()
    {
        var (vm, store, dialogs, dir) = Setup();
        using var _d = dir;
        dialogs.SiteEditor = _ => false;
        await vm.AddCommand.ExecuteAsync(null);
        dialogs.SiteEditor = _ => true; // Save pressed but host empty
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Empty(store.Sites);
    }

    [Fact]
    public async Task Delete_asks_first()
    {
        var (vm, store, dialogs, dir) = Setup();
        using var _d = dir;
        store.Save("Rig", new ConnectionProfile("h", 21, Protocol.Ftp, "u"));
        vm.Reload();
        dialogs.ConfirmAnswer = false;
        await vm.DeleteCommand.ExecuteAsync(vm.Sites.Single());
        Assert.Single(store.Sites);
        dialogs.ConfirmAnswer = true;
        await vm.DeleteCommand.ExecuteAsync(vm.Sites.Single());
        Assert.Empty(store.Sites);
        Assert.Empty(vm.Sites);
    }

    [Fact]
    public async Task Password_goes_to_secret_store_not_json()
    {
        var (vm, store, dialogs, dir) = Setup();
        using var _d = dir;
        dialogs.SiteEditor = e => { e.Name = "Rig"; e.Host = "h"; e.User = "ali"; e.Password = "SangatRahsia42"; return true; };
        await vm.AddCommand.ExecuteAsync(null);
        Assert.DoesNotContain("SangatRahsia42", File.ReadAllText(dir.Combine("sites.json")));
        Assert.Equal("SangatRahsia42", store.Resolve(store.Sites.Single()).Password);
    }

    [Fact]
    public void Sites_sorted_by_folder_then_name_and_connect_raises_event()
    {
        var (vm, store, _, dir) = Setup();
        using var _d = dir;
        store.Save("Zed", new ConnectionProfile("h", 21, Protocol.Ftp, "u"));
        store.Save("Beta", new ConnectionProfile("h", 21, Protocol.Ftp, "u"), "Home");
        store.Save("alpha", new ConnectionProfile("h", 21, Protocol.Ftp, "u"), "Home");
        vm.Reload();
        Assert.Equal(["Zed", "alpha", "Beta"], vm.Sites.Select(s => s.Name));
        Assert.Equal("ftp://h:21", vm.Sites[0].Address);

        Site? requested = null;
        vm.ConnectRequested += s => requested = s;
        vm.ConnectCommand.Execute(vm.Sites[1]);
        Assert.Equal("alpha", requested?.Name);
    }

    [Fact]
    public async Task Pin_saved_after_page_loaded_survives_edit_and_reaches_connect()
    {
        var (vm, store, dialogs, dir) = Setup();
        using var _d = dir;
        var site = store.Save("Rig", new ConnectionProfile("h", 21, Protocol.FtpsExplicit, "u"));
        vm.Reload();
        store.UpdatePin(site.Id, "AA:BB"); // trusted during a connect, page not reloaded

        Site? requested = null;
        vm.ConnectRequested += s => requested = s;
        vm.ConnectCommand.Execute(vm.Sites.Single());
        Assert.Equal("AA:BB", requested!.ProfileWithoutSecret.PinnedFingerprint);

        dialogs.SiteEditor = e => { e.Name = "Rig 2"; return true; };
        await vm.EditCommand.ExecuteAsync(vm.Sites.Single());
        Assert.Equal("AA:BB", store.Sites.Single().ProfileWithoutSecret.PinnedFingerprint);
    }

    [Fact]
    public void View_screen_opens_a_viewer_for_the_site_host_screen_port_and_login()
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = store.Save("Rig 4090", new ConnectionProfile("192.168.1.20", 2121, Protocol.FtpsExplicit, "ali", "rahsia123", PinnedFingerprint: "FT:P0"));
        store.UpdateScreen(site.Id, port: 2200);
        var opened = new List<(ScreenViewerTarget Target, Action<string> SavePin, Action<bool> SaveMuted)>();
        var vm = new SitesViewModel(store, new FakeDialogs(), (target, savePin, saveMuted, _) => opened.Add((target, savePin, saveMuted)));
        Assert.True(vm.CanViewScreen);

        vm.ViewScreenCommand.Execute(vm.Sites.Single());
        var (t, save, _) = Assert.Single(opened);
        Assert.Equal(new ScreenViewerTarget("Rig 4090", "192.168.1.20", 2200, null, "ali", "rahsia123", SiteId: t.SiteId), t); // FTP pin is not the screen pin

        save("SC:RE:EN");
        var after = store.Sites.Single();
        Assert.Equal("SC:RE:EN", after.ScreenFingerprint);
        Assert.Equal("FT:P0", after.ProfileWithoutSecret.PinnedFingerprint);

        vm.ViewScreenCommand.Execute(vm.Sites.Single()); // next time the screen pin is used
        Assert.Equal("SC:RE:EN", opened[1].Target.Pin);
    }

    [Fact]
    public void Screen_mute_is_remembered_per_site()
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        store.Save("Rig 4090", new ConnectionProfile("192.168.1.20", 2121, Protocol.FtpsExplicit, "ali", "rahsia123"));
        store.Save("Laptop", new ConnectionProfile("192.168.1.21", 2121, Protocol.FtpsExplicit, "ali", "rahsia123"));
        var opened = new List<(ScreenViewerTarget Target, Action<bool> SaveMuted)>();
        var vm = new SitesViewModel(store, new FakeDialogs(), (target, _, saveMuted, _) => opened.Add((target, saveMuted)));
        var rig = vm.Sites.Single(r => r.Name == "Rig 4090");

        vm.ViewScreenCommand.Execute(rig);
        Assert.False(opened[0].Target.Muted); // a new site starts unmuted
        opened[0].SaveMuted(true);
        Assert.True(new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore()).Sites.Single(s => s.Name == "Rig 4090").ScreenMuted);

        vm.ViewScreenCommand.Execute(vm.Sites.Single(r => r.Name == "Rig 4090"));
        Assert.True(opened[1].Target.Muted);
        vm.ViewScreenCommand.Execute(vm.Sites.Single(r => r.Name == "Laptop"));
        Assert.False(opened[2].Target.Muted); // per site
    }

    [Fact]
    public void Screen_level_is_remembered_per_site()
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        store.Save("Rig 4090", new ConnectionProfile("192.168.1.20", 2121, Protocol.FtpsExplicit, "ali", "rahsia123"));
        store.Save("Laptop", new ConnectionProfile("192.168.1.21", 2121, Protocol.FtpsExplicit, "ali", "rahsia123"));
        var opened = new List<(ScreenViewerTarget Target, Action<int> SaveVolume)>();
        var vm = new SitesViewModel(store, new FakeDialogs(), (target, _, _, saveVolume) => opened.Add((target, saveVolume)));

        vm.ViewScreenCommand.Execute(vm.Sites.Single(r => r.Name == "Rig 4090"));
        Assert.Equal(100, opened[0].Target.Volume); // a new site starts at 100 %
        opened[0].SaveVolume(150);
        Assert.Equal(150, new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore()).Sites.Single(s => s.Name == "Rig 4090").ScreenVolume);

        vm.ViewScreenCommand.Execute(vm.Sites.Single(r => r.Name == "Rig 4090"));
        Assert.Equal(150, opened[1].Target.Volume);
        vm.ViewScreenCommand.Execute(vm.Sites.Single(r => r.Name == "Laptop"));
        Assert.Equal(100, opened[2].Target.Volume); // per site
    }

    [Theory]
    [InlineData(999, 200)]
    [InlineData(-5, 0)]
    public void Out_of_range_saved_level_is_clamped_when_opening(int saved, int opens)
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = store.Save("Rig 4090", new ConnectionProfile("192.168.1.20", 2121, Protocol.FtpsExplicit, "ali", "rahsia123"));
        store.UpdateScreen(site.Id, volume: saved); // as if sites.json was edited by hand
        ScreenViewerTarget? target = null;
        var vm = new SitesViewModel(store, new FakeDialogs(), (t, _, _, _) => target = t);
        vm.ViewScreenCommand.Execute(vm.Sites.Single());
        Assert.Equal(opens, target!.Volume);
    }

    [Theory]
    [InlineData(SiteKind.PC, true)]
    [InlineData(SiteKind.Other, true)]
    [InlineData(SiteKind.PS5, false)]
    [InlineData(SiteKind.Phone, true)]
    public void View_screen_shows_only_for_kinds_that_have_a_screen_host(SiteKind kind, bool shown)
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        store.Save("Device", new ConnectionProfile("192.168.1.20", 2121, Protocol.Ftp, "u"), kind: kind);
        var vm = new SitesViewModel(store, new FakeDialogs(), (_, _, _, _) => { });
        Assert.Equal(shown, vm.Sites.Single().CanViewScreen);
        Assert.False(new SitesViewModel(store, new FakeDialogs()).Sites.Single().CanViewScreen); // no viewer on this device
    }

    [Fact]
    public async Task The_editor_saves_and_shows_the_chosen_kind()
    {
        var (vm, store, dialogs, dir) = Setup();
        using var _d = dir;
        dialogs.SiteEditor = e => { e.Name = "Phone"; e.Host = "192.168.1.9"; e.Kind = SiteKind.Phone; return true; };
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(SiteKind.Phone, store.Sites.Single().Kind);
        Assert.Equal(SiteKind.PC, SiteEditorViewModel.New().Kind);
        Assert.Equal(Enum.GetValues<SiteKind>(), dialogs.LastEditor!.Kinds);

        dialogs.SiteEditor = e => { Assert.Equal(SiteKind.Phone, e.Kind); e.Kind = SiteKind.Other; return true; };
        await vm.EditCommand.ExecuteAsync(vm.Sites.Single());
        Assert.Equal(SiteKind.Other, store.Sites.Single().Kind);
    }

    [Fact]
    public void Without_a_viewer_view_screen_is_hidden()
    {
        var (vm, _, _, dir) = Setup();
        using var _d = dir;
        Assert.False(vm.CanViewScreen);
    }

    [Fact]
    public async Task The_site_editor_sets_the_remote_screen_port()
    {
        var (vm, store, dialogs, dir) = Setup();
        using var _d = dir;
        dialogs.SiteEditor = e => { Assert.Equal(2122, e.ScreenPort); e.Name = "Rig"; e.Host = "10.0.0.5"; e.ScreenPort = 2200; return true; };
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(2200, store.Sites.Single().ScreenPort);

        dialogs.SiteEditor = e => { Assert.Equal(2200, e.ScreenPort); e.ScreenPort = 2300; return true; };
        await vm.EditCommand.ExecuteAsync(vm.Sites.Single());
        Assert.Equal(2300, store.Sites.Single().ScreenPort);

        var editor = SiteEditorViewModel.New();
        editor.Name = "x"; editor.Host = "y";
        editor.ScreenPort = 0;
        Assert.False(editor.IsValid);
    }
}
