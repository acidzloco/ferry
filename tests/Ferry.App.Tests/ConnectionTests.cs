using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests;

public class ConnectionTests
{
    private static (ConnectionViewModel Conn, SiteStore Sites, FakeDialogs Dialogs, TempDir Dir) Setup(AppSettings? settings = null)
    {
        var dir = new TempDir();
        var sites = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var dialogs = new FakeDialogs();
        var s = settings ?? new AppSettings();
        return (new ConnectionViewModel(sites, dialogs, () => s), sites, dialogs, dir);
    }

    [Fact]
    public async Task Connect_and_list_root()
    {
        await using var server = await LocalServer.StartAsync();
        File.WriteAllText(Path.Combine(server.Root.Path, "hello.txt"), "hi");
        var (conn, _, dialogs, dir) = Setup();
        using var _d = dir;
        await using var _c = conn;
        var pane = new RemotePaneViewModel(conn, dialogs);

        Assert.True(await conn.ConnectAsync(server.Profile(), null, CancellationToken.None));
        Assert.True(conn.IsConnected);
        Assert.Equal($"ali@127.0.0.1:{server.Port}", conn.Title);
        Assert.True(await pane.NavigateAsync("/"));
        Assert.Contains(pane.Entries, e => e.Name == "hello.txt" && e.Size == 2);
    }

    [Fact]
    public async Task Wrong_password_fails_with_error()
    {
        await using var server = await LocalServer.StartAsync();
        var (conn, _, _, dir) = Setup();
        using var _d = dir;
        await using var _c = conn;
        Assert.False(await conn.ConnectAsync(server.Profile() with { Password = "salah" }, null, CancellationToken.None));
        Assert.False(conn.IsConnected);
        Assert.NotNull(conn.Error);
    }

    [Fact]
    public async Task Ftps_unknown_cert_asks_once_pins_site_and_queue_never_asks()
    {
        await using var server = await LocalServer.StartAsync();
        var (conn, sites, dialogs, dir) = Setup();
        using var _d = dir;
        await using var _c = conn;
        var profile = server.Profile(Protocol.FtpsExplicit);
        var site = sites.Save("Rig", profile);

        Assert.True(await conn.ConnectAsync(sites.Resolve(site), site.Id, CancellationToken.None));
        Assert.Single(dialogs.Trusts);
        Assert.False(dialogs.Trusts[0].Changed);
        Assert.Equal(server.Fingerprint, dialogs.Trusts[0].Fingerprint);
        Assert.Equal(server.Fingerprint, sites.Sites.Single().ProfileWithoutSecret.PinnedFingerprint);

        var files = Enumerable.Range(0, 4).Select(i =>
        {
            var p = dir.Combine($"f{i}.bin");
            File.WriteAllBytes(p, new byte[1000 + i]);
            return p;
        }).ToList();
        var items = files.Select(f => conn.Queue!.EnqueueUpload(f, "/" + Path.GetFileName(f))).ToList();
        await conn.Queue!.WhenIdleAsync(CancellationToken.None);
        Assert.All(items, i => Assert.Equal(TransferState.Completed, i.State));
        Assert.Single(dialogs.Trusts);
    }

    [Fact]
    public async Task Changed_cert_warns_and_decline_stays_disconnected()
    {
        await using var server = await LocalServer.StartAsync();
        var (conn, sites, dialogs, dir) = Setup();
        using var _d = dir;
        await using var _c = conn;
        var site = sites.Save("Rig", server.Profile(Protocol.FtpsExplicit, pin: "AA:BB:CC"));
        dialogs.TrustAnswer = false;

        Assert.False(await conn.ConnectAsync(sites.Resolve(site), site.Id, CancellationToken.None));
        Assert.False(conn.IsConnected);
        Assert.Single(dialogs.Trusts);
        Assert.True(dialogs.Trusts[0].Changed);
        Assert.Equal("AA:BB:CC", sites.Sites.Single().ProfileWithoutSecret.PinnedFingerprint);
    }

    [Fact]
    public async Task Changed_cert_accepted_updates_pin()
    {
        await using var server = await LocalServer.StartAsync();
        var (conn, sites, dialogs, dir) = Setup();
        using var _d = dir;
        await using var _c = conn;
        var site = sites.Save("Rig", server.Profile(Protocol.FtpsExplicit, pin: "AA:BB:CC"));

        Assert.True(await conn.ConnectAsync(sites.Resolve(site), site.Id, CancellationToken.None));
        Assert.True(dialogs.Trusts.Single().Changed);
        Assert.Equal(server.Fingerprint, sites.Sites.Single().ProfileWithoutSecret.PinnedFingerprint);
    }

    [Theory]
    [InlineData(1, 2, 1)]
    [InlineData(4, 2, 2)]
    [InlineData(4, 3, 3)]
    public async Task Queue_parallelism_is_min_of_site_and_settings(int siteMax, int settingsParallelism, int expected)
    {
        await using var server = await LocalServer.StartAsync();
        var (conn, _, _, dir) = Setup(new AppSettings { Parallelism = settingsParallelism });
        using var _d = dir;
        await using var _c = conn;
        Assert.True(await conn.ConnectAsync(server.Profile(maxConnections: siteMax), null, CancellationToken.None));
        Assert.Equal(expected, conn.Parallelism);
    }
}
