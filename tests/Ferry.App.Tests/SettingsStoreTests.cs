using System.Net;
using Ferry.App.Services;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ferry-app-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

public class SettingsStoreTests
{
    [Fact]
    public void Missing_file_gives_defaults()
    {
        using var dir = new TempDir();
        var s = new SettingsStore(dir.Combine("settings.json")).Load();
        Assert.Equal(2, s.Parallelism);
        Assert.Equal(ConflictAction.Ask, s.DefaultConflict);
        Assert.Equal("Dark", s.Theme);
        Assert.Equal(2121, s.Server.Port);
        Assert.Equal(40000, s.Server.PassiveFirst);
        Assert.Equal(40100, s.Server.PassiveLast);
        Assert.True(s.Server.RequireTlsForNonLan);
        Assert.False(s.Server.StartWithApp);
        Assert.Equal(Ps5Launcher.Auto, s.Ps5PlayApp);
    }

    [Fact]
    public void Roundtrip_all_fields()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Combine("settings.json"));
        var s = new AppSettings
        {
            Parallelism = 3, DefaultConflict = ConflictAction.Rename, Theme = "Light", LastLocalPath = @"D:\Games", Ps5PlayApp = Ps5Launcher.OrbitPlay,
            Server = new ServerSettings { Port = 2222, PassiveFirst = 41000, PassiveLast = 41050, PassiveAddress = "203.0.113.9", RequireTlsForNonLan = false, StartWithApp = true, ShareFolder = @"E:\" },
        };
        store.Save(s);
        var r = store.Load();
        Assert.Equal(3, r.Parallelism);
        Assert.Equal(ConflictAction.Rename, r.DefaultConflict);
        Assert.Equal("Light", r.Theme);
        Assert.Equal(Ps5Launcher.OrbitPlay, r.Ps5PlayApp); // the choice survives a restart (stored by name)
        Assert.Equal(@"D:\Games", r.LastLocalPath);
        Assert.Equal(2222, r.Server.Port);
        Assert.Equal(41050, r.Server.PassiveLast);
        Assert.Equal("203.0.113.9", r.Server.PassiveAddress);
        Assert.False(r.Server.RequireTlsForNonLan);
        Assert.True(r.Server.StartWithApp);
        Assert.Equal(@"E:\", r.Server.ShareFolder);
    }

    [Fact]
    public void Corrupt_file_gives_defaults()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("settings.json"), "{ not json");
        Assert.Equal(2, new SettingsStore(dir.Combine("settings.json")).Load().Parallelism);
    }

    [Fact]
    public void Server_settings_to_options()
    {
        var o = new ServerSettings { Port = 2300, PassiveFirst = 40500, PassiveLast = 40600, PassiveAddress = "203.0.113.9", RequireTlsForNonLan = false }.ToOptions();
        Assert.Equal(2300, o.Port);
        Assert.Equal(40500, o.PassiveFirst);
        Assert.Equal(40600, o.PassiveLast);
        Assert.Equal(IPAddress.Parse("203.0.113.9"), o.PassiveAddress);
        Assert.False(o.RequireTlsForNonLan);
        Assert.Null(new ServerSettings { PassiveAddress = "not an ip" }.ToOptions().PassiveAddress);
    }

    [Fact]
    public void App_paths_live_under_root()
    {
        var p = new AppPaths(@"C:\x\Ferry");
        Assert.Equal(@"C:\x\Ferry\settings.json", p.Settings);
        Assert.Equal(@"C:\x\Ferry\sites.json", p.Sites);
        Assert.Equal(@"C:\x\Ferry\users.json", p.Users);
        Assert.Equal(@"C:\x\Ferry\server.pfx", p.Certificate);
        Assert.Equal(@"C:\x\Ferry\secrets.dat", p.Secrets);
        Assert.EndsWith("Ferry", AppPaths.Default.Root);
    }

}

public class AcceptFromSettingTests
{
    [Fact]
    public void Defaults_to_trusted_and_round_trips_as_text()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Combine("settings.json"));
        var s = store.Load();
        Assert.Equal(Ferry.Core.Server.AcceptFrom.Trusted, s.Server.AcceptFrom);
        Assert.Equal(Ferry.Core.Server.AcceptFrom.Trusted, s.Server.ToOptions().AcceptFrom);
        s.Server.AcceptFrom = Ferry.Core.Server.AcceptFrom.Anywhere;
        store.Save(s);
        Assert.Contains("\"AcceptFrom\": \"Anywhere\"", File.ReadAllText(dir.Combine("settings.json")));
        Assert.Equal(Ferry.Core.Server.AcceptFrom.Anywhere, store.Load().Server.ToOptions().AcceptFrom);
    }
}
