using System.Net;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.Core.Discovery;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public class DevicePresenceTests
{
    private sealed class World : IDisposable
    {
        public List<Site> Sites { get; } = [];
        public HashSet<Guid> InUse { get; } = [];
        public Dictionary<Guid, bool?> Push { get; } = [];
        public List<DiscoveredHost> Found { get; } = [];
        public FakeTimeProvider Time { get; } = new();
        public List<string> Probed { get; } = [];
        public bool Answers { get; set; } = true;
        public Func<Task>? BeforeAnswer { get; set; }
        public Dictionary<string, IPAddress[]> Names { get; } = [];
        public DevicePresence Presence { get; }

        public World() => Presence = new DevicePresence(() => Sites.ToList(), InUse.Contains, id => Push.GetValueOrDefault(id), () => Found, Time,
            async (host, port, _) =>
            {
                lock (Probed) Probed.Add($"{host}:{port}");
                if (BeforeAnswer != null) await BeforeAnswer();
                return Answers;
            },
            (name, _) => Names.TryGetValue(name, out var a) ? Task.FromResult(a) : throw new System.Net.Sockets.SocketException());

        public Site Add(string host, SiteKind kind = SiteKind.PC, int port = 2121)
        {
            var s = new Site(Guid.NewGuid(), host, new ConnectionProfile(host, port, Protocol.Ftp, "u"), null, null, null) { Kind = kind };
            Sites.Add(s);
            return s;
        }

        public void Dispose() => Presence.Dispose();
    }

    [Fact]
    public async Task A_lan_or_tailscale_device_that_answers_is_connected()
    {
        using var w = new World();
        var (lan, tail) = (w.Add("192.168.1.31"), w.Add("100.101.102.103"));
        Assert.Equal(Presence.Saved, w.Presence.Of(lan.Id)); // nothing known yet
        await w.Presence.CheckNowAsync();
        Assert.Equal(Presence.Connected, w.Presence.Of(lan.Id));
        Assert.Equal(Presence.Connected, w.Presence.Of(tail.Id));
        Assert.Equal(["100.101.102.103:2121", "192.168.1.31:2121"], w.Probed.Order());
    }

    [Fact]
    public async Task A_public_address_and_a_ps5_are_never_probed()
    {
        using var w = new World();
        var web = w.Add("8.8.8.8");
        var ps5 = w.Add("192.168.1.40", SiteKind.PS5);
        w.Names["mixed.example"] = [IPAddress.Parse("192.168.1.9"), IPAddress.Parse("8.8.8.8")];
        var mixed = w.Add("mixed.example");
        await w.Presence.CheckNowAsync();
        Assert.Empty(w.Probed);
        Assert.All(new[] { web, ps5, mixed }, s => Assert.Equal(Presence.Saved, w.Presence.Of(s.Id)));
        w.Push[ps5.Id] = true;
        Assert.Equal(Presence.Connected, w.Presence.Of(ps5.Id));
        w.Push[ps5.Id] = false;
        Assert.Equal(Presence.Offline, w.Presence.Of(ps5.Id));
    }

    [Fact]
    public async Task A_name_on_the_lan_is_probed_and_an_unknown_name_is_a_miss()
    {
        using var w = new World();
        w.Names["rig.local"] = [IPAddress.Parse("192.168.1.31")];
        var (known, unknown) = (w.Add("rig.local"), w.Add("gone.local"));
        await w.Presence.CheckNowAsync();
        await w.Presence.CheckNowAsync();
        Assert.Equal(Presence.Connected, w.Presence.Of(known.Id));
        Assert.Equal(Presence.Offline, w.Presence.Of(unknown.Id));
        Assert.All(w.Probed, p => Assert.Equal("192.168.1.31:2121", p)); // the checked address, not the name again
    }

    [Fact]
    public async Task In_use_and_discovery_need_no_probe()
    {
        using var w = new World();
        var (used, found) = (w.Add("8.8.4.4"), w.Add("192.168.1.50"));
        w.InUse.Add(used.Id);
        w.Found.Add(new DiscoveredHost("x", "Phone", "phone.local", "id", 2121, 0, [IPAddress.Parse("192.168.1.50")], w.Time.GetUtcNow()));
        await w.Presence.CheckNowAsync();
        Assert.Empty(w.Probed);
        Assert.Equal(Presence.Connected, w.Presence.Of(used.Id));
        Assert.Equal(Presence.Connected, w.Presence.Of(found.Id));
    }

    [Fact]
    public async Task One_miss_is_forgiven_two_are_offline_and_an_answer_brings_it_back()
    {
        using var w = new World();
        var s = w.Add("192.168.1.31");
        var changes = 0;
        w.Presence.Changed += () => changes++;
        await w.Presence.CheckNowAsync();
        await w.Presence.CheckNowAsync();
        Assert.Equal(1, changes); // only a real change
        w.Answers = false;
        await w.Presence.CheckNowAsync();
        Assert.Equal(Presence.Connected, w.Presence.Of(s.Id));
        await w.Presence.CheckNowAsync();
        Assert.Equal(Presence.Offline, w.Presence.Of(s.Id));
        w.Answers = true;
        await w.Presence.CheckNowAsync();
        Assert.Equal(Presence.Connected, w.Presence.Of(s.Id));
        Assert.Equal(3, changes);
    }

    [Fact]
    public async Task It_checks_every_30_seconds_only_while_active()
    {
        using var w = new World();
        w.Add("192.168.1.31");
        w.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(w.Probed);
        w.Presence.IsActive = true;
        await Until(() => w.Probed.Count == 1);
        w.Time.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Single(w.Probed);
        w.Time.Advance(TimeSpan.FromSeconds(1));
        await Until(() => w.Probed.Count == 2);
        w.Presence.IsActive = false;
        w.Time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2, w.Probed.Count);
    }

    [Fact]
    public async Task A_site_deleted_or_moved_during_its_check_keeps_no_answer()
    {
        using var w = new World();
        var (gone, moved) = (w.Add("192.168.1.31"), w.Add("192.168.1.32"));
        w.BeforeAnswer = () =>
        {
            lock (w.Sites)
                if (w.Sites.Remove(gone))
                    w.Sites[w.Sites.IndexOf(moved)] = moved with { ProfileWithoutSecret = moved.ProfileWithoutSecret with { Host = "8.8.8.8" } };
            return Task.CompletedTask;
        };
        await w.Presence.CheckNowAsync();
        Assert.Equal(Presence.Saved, w.Presence.Of(gone.Id));
        Assert.Equal(Presence.Saved, w.Presence.Of(moved.Id));
    }

    [Fact]
    public async Task The_real_probe_is_not_a_failed_login_on_a_ferry_server()
    {
        await using var server = await LocalServer.StartAsync();
        for (var i = 0; i < 10; i++) Assert.True(await DevicePresence.TcpProbeAsync("127.0.0.1", server.Port, CancellationToken.None));
        // Five failures would block this address.
        await using var remote = RemoteFactory.Create(server.Profile(), NeverTrust.Instance);
        await remote.ConnectAsync(CancellationToken.None);
        Assert.True(remote.IsConnected);
        var closed = server.Port;
        await server.StopAsync();
        Assert.False(await DevicePresence.TcpProbeAsync("127.0.0.1", closed, CancellationToken.None));
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }
}
