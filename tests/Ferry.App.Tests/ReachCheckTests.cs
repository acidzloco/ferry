using System.Net;
using System.Net.Sockets;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Desktop;

namespace Ferry.App.Tests;

public class ReachCheckTests
{
    private const string Exe = @"C:\Apps\Ferry\Ferry.exe";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FirewallRule Rule(bool allows, string? program = Exe, int profiles = 7, bool enabled = true, int protocol = 6, string? ports = "*") =>
        new("ferry", program, allows, enabled, profiles, protocol, ports);

    [Fact]
    public void A_block_beats_an_allow() =>
        Assert.Equal(FirewallState.Blocked, FirewallRules.Judge([Rule(true), Rule(false)], Exe, FirewallRules.Private));

    [Fact]
    public void Only_this_very_program_counts()
    {
        Assert.Equal(FirewallState.NoRule, FirewallRules.Judge([Rule(true, @"C:\Apps\Old\Ferry.exe"), Rule(true, null)], Exe, 2));
        Assert.Equal(FirewallState.Open, FirewallRules.Judge([Rule(false, @"C:\Apps\Old\Ferry.exe"), Rule(true, Exe.ToLowerInvariant())], Exe, 2));
    }

    [Fact]
    public void Rules_that_do_not_apply_do_not_count()
    {
        Assert.Equal(FirewallState.Open, FirewallRules.Judge([Rule(true), Rule(false, enabled: false), Rule(false, protocol: 17), Rule(false, profiles: 4)], Exe, 2));
        Assert.Equal(FirewallState.NoRule, FirewallRules.Judge([Rule(true, profiles: 4), Rule(true, protocol: 17), Rule(true, ports: "80"), Rule(true, enabled: false)], Exe, 2));
        Assert.Equal(FirewallState.Blocked, FirewallRules.Judge([Rule(true), Rule(false, profiles: 4)], Exe, 2 | 4)); // Tailscale on a "Public" network
    }

    [Fact]
    public void Block_all_incoming_is_told_apart_because_Allow_cannot_help()
    {
        Assert.True(FirewallRules.BlocksAll(2 | 4, _ => true));
        Assert.True(FirewallRules.BlocksAll(2, p => p == 2));
        Assert.False(FirewallRules.BlocksAll(2 | 4, p => p == 4)); // the home network still lets rules work
        Assert.False(FirewallRules.BlocksAll(0, _ => true));
        var found = Assert.Single(ReachCheck.ThisPc(true, true, true, NetworkProfile.Private, true, FirewallState.BlocksAll));
        Assert.Equal((false, PcFix.None), (found.Ok, found.Fix));
        Assert.Contains("all incoming connections", found.Text);
    }

    [Fact]
    public void The_real_firewall_can_be_read()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(FirewallState.NoRule, new WindowsFirewall(@"C:\No\Such\Ferry.exe").Read() is var s && s == FirewallState.Open ? FirewallState.NoRule : s); // Open = firewall off here
    }

    [Fact]
    public void This_pc_lists_what_is_in_the_way()
    {
        Assert.True(Assert.Single(ReachCheck.ThisPc(true, true, true, NetworkProfile.Private, false, FirewallState.Open)).Ok);
        Assert.True(Assert.Single(ReachCheck.ThisPc(true, false, false, null, true, FirewallState.Open)).Ok);
        var bad = ReachCheck.ThisPc(false, false, true, NetworkProfile.Public, false, FirewallState.Blocked);
        Assert.All(bad, f => Assert.False(f.Ok));
        Assert.Equal([PcFix.None, PcFix.AllowFirewall, PcFix.StartFiles, PcFix.StartScreen], bad.Select(f => f.Fix));
        Assert.Contains("Public", bad[0].Text);
        Assert.Equal(PcFix.AllowFirewall, Assert.Single(ReachCheck.ThisPc(true, true, true, NetworkProfile.Private, true, FirewallState.NoRule)).Fix);
        Assert.False(Assert.Single(ReachCheck.ThisPc(true, true, true, null, false, FirewallState.Open)).Ok);
    }

    [Theory]
    [InlineData(Reach.Connected, Reach.Connected, "100.64.0.3", "over Tailscale")]
    [InlineData(Reach.Connected, Reach.Connected, "192.168.1.3", "on this network")]
    [InlineData(Reach.Connected, Reach.Refused, "192.168.1.3", "Remote screen is off")]
    [InlineData(Reach.Connected, Reach.NoAnswer, "192.168.1.3", "firewall")]
    [InlineData(Reach.Refused, Reach.Connected, "192.168.1.3", "File sharing is off")]
    [InlineData(Reach.Refused, Reach.Refused, null, "is on, but")]
    [InlineData(Reach.NoAnswer, Reach.NoAnswer, null, "asleep")]
    [InlineData(Reach.LoginRefused, Reach.Connected, "192.168.1.3", "Pair the two again")]
    [InlineData(Reach.WrongDevice, Reach.NoAnswer, null, "Another device")]
    public void Each_outcome_has_its_own_words(Reach files, Reach screen, string? host, string expected) =>
        Assert.Contains(expected, ReachCheck.Describe("Desk", new ReachResult(files, screen, host)));

    [Fact]
    public async Task A_real_server_answers_and_a_closed_port_refuses()
    {
        using var dir = new TempDir();
        var users = new UserStore(dir.Combine("users.json"));
        users.AddOrUpdate("ali", "rahsia123", Directory.CreateDirectory(dir.Combine("share")).FullName, false);
        var cert = CertificateProvider.LoadOrCreate(dir.Combine("server.pfx"));
        await using var server = new FtpServer(new FtpServerOptions { BindAddress = IPAddress.Loopback, Port = 0 }, users, cert);
        await server.StartAsync(Ct);
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var closed = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        var login = new ConnectionProfile("127.0.0.1", server.Port, Protocol.FtpsExplicit, "ali", "rahsia123", PinnedFingerprint: CertificateProvider.Fingerprint(cert));
        var site = new Site(Guid.NewGuid(), "Desk", login, null, null, null) { ScreenPort = closed };

        Assert.Equal(new ReachResult(Reach.Connected, Reach.Refused, "127.0.0.1"), await ReachCheck.DeviceAsync(site, login, Ct));
        Assert.Equal(Reach.LoginRefused, (await ReachCheck.DeviceAsync(site, login with { Password = "wrong" }, Ct)).Files);
        Assert.Equal(Reach.WrongDevice, (await ReachCheck.DeviceAsync(site, login with { PinnedFingerprint = new string('0', 95) }, Ct)).Files);
        Assert.Null((await ReachCheck.DeviceAsync(site with { Kind = SiteKind.PS5 }, login, Ct)).Screen);
    }
}
