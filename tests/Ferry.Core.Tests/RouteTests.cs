using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public sealed class RouteTests : IAsyncDisposable
{
    private readonly TempDir _dir = new();
    private readonly List<FtpServer> _servers = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _servers) await s.DisposeAsync();
        _dir.Dispose();
    }

    private static X509Certificate2 NewCert()
    {
        using var rsa = RSA.Create(2048);
        using var c = new CertificateRequest("CN=Ferry", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    private async Task<(FtpServer Server, string Pin, ConcurrentQueue<string> Log)> ServerAsync(string ip, int port = 0, string password = "rahsia123")
    {
        var users = new UserStore(_dir.Combine($"users-{Guid.NewGuid():N}.json"));
        var root = Directory.CreateDirectory(_dir.Combine("share")).FullName;
        users.AddOrUpdate("ali", password, root, false);
        var cert = NewCert();
        var server = new FtpServer(new FtpServerOptions { BindAddress = IPAddress.Parse(ip), Port = port }, users, cert);
        var log = new ConcurrentQueue<string>();
        server.Activity += log.Enqueue;
        await server.StartAsync(CancellationToken.None);
        _servers.Add(server);
        return (server, CertificateProvider.Fingerprint(cert), log);
    }

    private static ConnectionProfile Profile(int port, string pin, params string[] hosts) =>
        new(hosts[0], port, Protocol.FtpsExplicit, "ali", "rahsia123", PinnedFingerprint: pin) { OtherHosts = hosts[1..] };

    private static async Task<string> ReachedAsync(ConnectionProfile p)
    {
        await using var remote = new FtpRemote(p, new Refuse());
        await remote.ConnectAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        return remote.Host;
    }

    private sealed class Refuse : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprint) => throw new InvalidOperationException("nobody may be asked");
    }

    [Fact]
    public async Task The_first_address_is_used_when_it_works()
    {
        var a = await ServerAsync("127.0.0.1");
        Assert.Equal("127.0.0.1", await ReachedAsync(Profile(a.Server.Port, a.Pin, "127.0.0.1", "127.0.0.2")));
    }

    [Fact]
    public async Task A_dead_first_address_falls_to_the_next()
    {
        var b = await ServerAsync("127.0.0.2");
        Assert.Equal("127.0.0.2", await ReachedAsync(Profile(b.Server.Port, b.Pin, "127.0.0.1", "127.0.0.2")));
    }

    [Fact]
    public async Task An_address_that_accepts_and_says_nothing_is_passed_over()
    {
        // Seen for real: a VPN router that accepts a connection to any address at all.
        var b = await ServerAsync("127.0.0.2");
        var silent = new TcpListener(IPAddress.Loopback, b.Server.Port);
        silent.Start();
        try
        {
            var began = DateTime.UtcNow;
            Assert.Equal("127.0.0.2", await ReachedAsync(Profile(b.Server.Port, b.Pin, "127.0.0.1", "127.0.0.2")));
            Assert.True(DateTime.UtcNow - began < TimeSpan.FromSeconds(4));
        }
        finally { silent.Stop(); }
    }

    [Fact]
    public async Task A_stranger_at_the_home_address_is_passed_over_and_told_nothing()
    {
        var mine = await ServerAsync("127.0.0.2");
        var stranger = await ServerAsync("127.0.0.1", mine.Server.Port);
        Assert.Equal("127.0.0.2", await ReachedAsync(Profile(mine.Server.Port, mine.Pin, "127.0.0.1", "127.0.0.2")));
        Assert.DoesNotContain(stranger.Log, l => l.Contains("ali"));
    }

    [Fact]
    public async Task Only_a_stranger_answering_is_an_error_that_cannot_be_accepted()
    {
        var stranger = await ServerAsync("127.0.0.1");
        var e = await Assert.ThrowsAsync<NotThatDeviceException>(() => ReachedAsync(Profile(stranger.Server.Port, new string('0', 95), "127.0.0.1")));
        Assert.Contains("127.0.0.1", e.Message);
        Assert.DoesNotContain(stranger.Log, l => l.Contains("ali"));
    }

    [Fact]
    public async Task A_refused_login_is_final()
    {
        var a = await ServerAsync("127.0.0.1", password: "something-else");
        var e = await Assert.ThrowsAnyAsync<Exception>(() => ReachedAsync(Profile(a.Server.Port, a.Pin, "127.0.0.1", "127.0.0.2")));
        Assert.IsNotType<IOException>(e);
        Assert.True(e is FluentFTP.Exceptions.FtpAuthenticationException, e.ToString());
    }

    [Fact]
    public async Task Nobody_there_says_so()
    {
        var a = await ServerAsync("127.0.0.1");
        var port = a.Server.Port;
        await a.Server.StopAsync();
        Assert.Equal(SocketError.ConnectionRefused, (await Assert.ThrowsAsync<SocketException>(() => ReachedAsync(Profile(port, a.Pin, "127.0.0.1", "127.0.0.2")))).SocketErrorCode);
    }

    [Fact]
    public void Discovery_moves_a_paired_device_and_keeps_its_tailscale_address()
    {
        var store = new SiteStore(_dir.Combine("sites.json"), new InMemorySecretStore());
        var p = new ConnectionProfile("192.168.1.30", 2121, Protocol.FtpsExplicit, "ali", "pw");
        var id = store.SavePaired("DEV", "Phone", SiteKind.Phone, p, ["100.64.0.9"], 2122, "AA").Id;
        for (var i = 31; i < 36; i++) store.SeenAt("DEV", $"192.168.1.{i}");
        store.SeenAt("DEV", "192.168.1.35");
        store.SeenAt("OTHER", "192.168.1.99");
        var site = Assert.Single(store.Sites);
        Assert.Equal(["192.168.1.35", "192.168.1.34", "192.168.1.33", "100.64.0.9"], site.Hosts);
        Assert.Equal(("AA", "AA", "pw"), (site.ScreenFingerprint, site.ProfileWithoutSecret.PinnedFingerprint, store.Resolve(site).Password));
        Assert.Equal(site.OtherHosts, store.Resolve(site).OtherHosts);
        Assert.Equal(id, site.Id);
    }

    [Fact]
    public void A_site_typed_by_hand_has_no_routes()
    {
        var store = new SiteStore(_dir.Combine("sites.json"), new InMemorySecretStore());
        var site = store.Save("Rig", new ConnectionProfile("192.168.1.2", 21, Protocol.FtpsExplicit, "ali", "pw"));
        Assert.Null(store.Resolve(site).OtherHosts);
        Assert.Equal(["192.168.1.2"], site.Hosts);
    }
}
