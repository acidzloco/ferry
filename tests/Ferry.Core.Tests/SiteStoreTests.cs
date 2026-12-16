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
}
