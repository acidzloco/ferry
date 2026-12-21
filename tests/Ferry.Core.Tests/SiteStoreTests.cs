using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class SiteStoreTests
{
    [Fact]
    public void Password_goes_to_secret_store_not_json()
    {
        using var dir = new TempDir();
        var json = dir.Combine("sites.json");
        var secrets = new InMemorySecretStore();
        var store = new SiteStore(json, secrets);
        var site = store.Save("Rig 4090", new ConnectionProfile("192.168.1.20", 2121, Protocol.Ftp, "ali", "rahsia123"), folder: "Home");
        Assert.DoesNotContain("rahsia123", File.ReadAllText(json));
        Assert.Null(site.ProfileWithoutSecret.Password);
        Assert.Equal("rahsia123", secrets.Get($"site:{site.Id}"));

        var reloaded = new SiteStore(json, secrets);
        var s = Assert.Single(reloaded.Sites);
        Assert.Equal("Rig 4090", s.Name);
        Assert.Equal("Home", s.Folder);
        Assert.Equal("rahsia123", reloaded.Resolve(s).Password);
    }

    [Fact]
    public void Delete_removes_secret()
    {
        using var dir = new TempDir();
        var secrets = new InMemorySecretStore();
        var store = new SiteStore(dir.Combine("s.json"), secrets);
        var site = store.Save("x", new ConnectionProfile("h", 21, Protocol.Ftp, "u", "p"));
        store.Delete(site.Id);
        Assert.Empty(store.Sites);
        Assert.Null(secrets.Get($"site:{site.Id}"));
    }

    [Fact]
    public void Pin_and_last_paths_persist()
    {
        using var dir = new TempDir();
        var secrets = new InMemorySecretStore();
        var store = new SiteStore(dir.Combine("s.json"), secrets);
        var site = store.Save("x", new ConnectionProfile("h", 990, Protocol.FtpsImplicit, "u", "p"));
        store.UpdatePin(site.Id, "AA:BB");
        store.UpdateLastPaths(site.Id, "/data", @"C:\Games");
        var s = Assert.Single(new SiteStore(dir.Combine("s.json"), secrets).Sites);
        Assert.Equal("AA:BB", s.ProfileWithoutSecret.PinnedFingerprint);
        Assert.Equal("/data", s.LastRemotePath);
        Assert.Equal(@"C:\Games", s.LastLocalPath);
    }

    [Fact]
    public void Ps5_site_with_one_connection_roundtrips()
    {
        using var dir = new TempDir();
        var secrets = new InMemorySecretStore();
        var store = new SiteStore(dir.Combine("s.json"), secrets);
        store.Save("PS5", new ConnectionProfile("192.168.1.50", 2121, Protocol.Ftp, "anonymous", MaxConnections: 1));
        var s = Assert.Single(new SiteStore(dir.Combine("s.json"), secrets).Sites);
        Assert.Equal(1, s.ProfileWithoutSecret.MaxConnections);
        Assert.Equal(2121, s.ProfileWithoutSecret.Port);
        Assert.Null(new SiteStore(dir.Combine("s.json"), secrets).Resolve(s).Password);
    }

    [Fact]
    public void Save_same_name_updates_and_clearing_password_removes_secret()
    {
        using var dir = new TempDir();
        var secrets = new InMemorySecretStore();
        var store = new SiteStore(dir.Combine("s.json"), secrets);
        var a = store.Save("x", new ConnectionProfile("h", 21, Protocol.Ftp, "u", "p"));
        var b = store.Save("x", new ConnectionProfile("h2", 21, Protocol.Ftp, "u"), id: a.Id);
        Assert.Equal(a.Id, b.Id);
        Assert.Single(store.Sites);
        Assert.Equal("h2", store.Sites[0].ProfileWithoutSecret.Host);
        Assert.Null(secrets.Get($"site:{a.Id}"));
    }

    [Fact]
    public void ScreenVolume_round_trips_and_old_files_load_100()
    {
        using var dir = new TempDir();
        var json = dir.Combine("sites.json");
        var store = new SiteStore(json, new InMemorySecretStore());
        var site = store.Save("Rig", new ConnectionProfile("10.0.0.5", 2121, Protocol.FtpsExplicit, "ali", "pw"));
        Assert.Equal(100, store.Sites.Single().ScreenVolume); // a new site starts at 100 %
        store.UpdateScreen(site.Id, volume: 150);
        store.UpdateScreen(site.Id, muted: true); // another screen field leaves the level alone
        var reloaded = new SiteStore(json, new InMemorySecretStore()).Sites.Single();
        Assert.Equal(150, reloaded.ScreenVolume);
        Assert.True(reloaded.ScreenMuted);

        File.WriteAllText(json, """
            [{"Id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","Name":"Rig","ProfileWithoutSecret":{"Host":"10.0.0.5","Port":2121,
              "Protocol":"FtpsExplicit","User":"ali","MaxConnections":2},"ScreenMuted":true}]
            """);
        Assert.Equal(100, Assert.Single(new SiteStore(json, new InMemorySecretStore()).Sites).ScreenVolume);
    }

    [Fact]
    public void Old_sites_json_without_screen_fields_loads_with_port_2122()
    {
        using var dir = new TempDir();
        var json = dir.Combine("sites.json");
        File.WriteAllText(json, """
            [{"Id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","Name":"Rig","ProfileWithoutSecret":{"Host":"10.0.0.5","Port":2121,
              "Protocol":"FtpsExplicit","User":"ali","PinnedFingerprint":"AA:BB","MaxConnections":2},"Folder":null,
              "LastRemotePath":"/","LastLocalPath":null}]
            """);
        var site = Assert.Single(new SiteStore(json, new InMemorySecretStore()).Sites);
        Assert.Equal(2122, site.ScreenPort);
        Assert.Null(site.ScreenFingerprint);
        Assert.Equal("AA:BB", site.ProfileWithoutSecret.PinnedFingerprint);
        Assert.Equal(SiteKind.PC, site.Kind); // v0.5 files have no kind: a PC, never guessed from name or port
    }

    [Fact]
    public void Kind_round_trips_and_is_kept_when_editing_without_one()
    {
        using var dir = new TempDir();
        var json = dir.Combine("sites.json");
        var store = new SiteStore(json, new InMemorySecretStore());
        var ps5 = store.Save("Console", new ConnectionProfile("192.168.1.50", 2121, Protocol.Ftp, "anonymous"), kind: SiteKind.PS5);
        Assert.Contains("\"Kind\": \"PS5\"", File.ReadAllText(json).Replace("\"Kind\":\"", "\"Kind\": \""));
        Assert.Equal(SiteKind.PS5, Assert.Single(new SiteStore(json, new InMemorySecretStore()).Sites).Kind);

        store.Save("Console 2", new ConnectionProfile("192.168.1.50", 2121, Protocol.Ftp, "anonymous"), id: ps5.Id);
        Assert.Equal(SiteKind.PS5, Assert.Single(store.Sites).Kind);
    }

    [Fact]
    public void Screen_pin_and_port_survive_reload_and_editing_the_site()
    {
        using var dir = new TempDir();
        var json = dir.Combine("sites.json");
        var secrets = new InMemorySecretStore();
        var store = new SiteStore(json, secrets);
        var site = store.Save("Rig", new ConnectionProfile("10.0.0.5", 2121, Protocol.FtpsExplicit, "ali", "x"));
        store.UpdateScreen(site.Id, port: 2200, fingerprint: "11:22");
        store.Save("Rig renamed", new ConnectionProfile("10.0.0.5", 2121, Protocol.FtpsExplicit, "ali", "x"), id: site.Id);
        var s = Assert.Single(new SiteStore(json, secrets).Sites);
        Assert.Equal((2200, "11:22"), (s.ScreenPort, s.ScreenFingerprint));
        Assert.Null(s.ProfileWithoutSecret.PinnedFingerprint); // the screen pin is its own field
    }

    [Fact]
    public void Pointing_a_site_at_another_host_forgets_its_screen_pin()
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = store.Save("Rig", new ConnectionProfile("10.0.0.5", 2121, Protocol.FtpsExplicit, "ali", "x"));
        store.UpdateScreen(site.Id, port: 2200, fingerprint: "11:22");
        store.Save("Rig", new ConnectionProfile("10.0.0.5", 2121, Protocol.FtpsExplicit, "abu", "x"), id: site.Id);
        Assert.Equal("11:22", store.Sites.Single().ScreenFingerprint); // same PC: kept

        store.Save("Rig", new ConnectionProfile("10.0.0.9", 2121, Protocol.FtpsExplicit, "abu", "x"), id: site.Id);
        var s = store.Sites.Single();
        Assert.Null(s.ScreenFingerprint); // another PC: its identity is not the old one's
        Assert.Equal(2200, s.ScreenPort);
    }

    [Fact]
    public void The_screen_port_can_be_set_when_saving()
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = store.Save("Rig", new ConnectionProfile("10.0.0.5", 2121, Protocol.Ftp, "ali", "x"), screenPort: 2300);
        Assert.Equal(2300, site.ScreenPort);
        store.Save("Rig", new ConnectionProfile("10.0.0.5", 2121, Protocol.Ftp, "ali", "x"), id: site.Id);
        Assert.Equal(2300, store.Sites.Single().ScreenPort); // not given: unchanged
    }

    [Fact]
    public void Push_settings_persist_and_survive_an_edit()
    {
        using var dir = new TempDir();
        var json = dir.Combine("sites.json");
        var store = new SiteStore(json, new InMemorySecretStore());
        var changes = 0;
        store.Changed += () => changes++;
        var site = store.Save("PS5", new ConnectionProfile("192.168.1.5", 2121, Protocol.Ftp, "anonymous", null, MaxConnections: 1), kind: SiteKind.PS5);
        store.UpdatePush(site.Id, @"D:\Staging\PS5", "/data/games", enabled: true, verifyReadBack: true);
        store.Save("PS5 Ruang Tamu", new ConnectionProfile("192.168.1.5", 2121, Protocol.Ftp, "anonymous", null, MaxConnections: 1), id: site.Id);
        var s = Assert.Single(new SiteStore(json, new InMemorySecretStore()).Sites);
        Assert.Equal(("PS5 Ruang Tamu", @"D:\Staging\PS5", "/data/games", true, true),
            (s.Name, s.StagingFolder, s.PushTarget, s.PushEnabled, s.PushVerifyReadBack));
        Assert.Equal(3, changes);
    }
}
