using System.Net;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;
using FluentFTP;
using FluentFTP.Exceptions;

namespace Ferry.Core.Tests;

public class NetworkTrustTests
{
    private sealed class FakeAdapters(Dictionary<string, AdapterInfo> byLocalIp) : IAdapterLookup
    {
        public AdapterInfo? AdapterFor(IPAddress local) => byLocalIp.GetValueOrDefault(local.ToString());
    }

    private static readonly NetworkTrust Trust = new(new FakeAdapters(new()
    {
        ["192.168.1.10"] = new("eth", "Ethernet", IsTailscale: false, NetworkProfile.Private),
        ["10.0.0.5"] = new("wifi", "WiFi", IsTailscale: false, NetworkProfile.Public),
        ["172.16.0.2"] = new("corp", "Corp", IsTailscale: false, NetworkProfile.Domain),
        ["192.168.50.2"] = new("odd", "Odd", IsTailscale: false, NetworkProfile.Unknown),
        ["100.101.102.103"] = new("ts", "Tailscale", IsTailscale: true, NetworkProfile.Unknown),
        ["100.70.0.9"] = new("cgnat", "Mobile hotspot", IsTailscale: false, NetworkProfile.Private),
    }));

    private static Trust C(string local, string remote) => Trust.Classify(IPAddress.Parse(local), IPAddress.Parse(remote));

    [Theory]
    [InlineData("Tailscale", "Tailscale Tunnel", true, "100.80.1.2")]
    [InlineData("tailscale0", "", true, "100.80.1.2")]
    [InlineData("tun0", "tun0", true, "100.80.1.2", "fd7a:115c:a1e0::1:2")] // Android names every VPN "tun0"
    [InlineData("tun0", "tun0", false, "100.80.1.2")]                       // another VPN that uses the same IPv4 range
    [InlineData("tun0", "tun0", false, "10.8.0.2", "fd00::2")]
    [InlineData("rmnet0", "rmnet0", false, "100.80.1.2", "2001:db8::1")]    // a mobile carrier's own shared range
    [InlineData("wlan0", "wlan0", false, "100.80.1.2", "fd7a:115c:a1e0::1:2")]
    public void Tailscale_is_known_by_its_name_or_on_android_by_its_own_ipv6_range(string name, string description, bool expected, params string[] addresses) =>
        Assert.Equal(expected, SystemAdapterLookup.IsTailscaleAdapter(name, description, addresses.Select(IPAddress.Parse)));

    [Fact] public void Loopback_is_local() => Assert.Equal(Server.Trust.Local, C("127.0.0.1", "127.0.0.1"));
    [Fact] public void Ipv6_loopback_is_local() => Assert.Equal(Server.Trust.Local, C("::1", "::1"));
    [Fact] public void Tailnet_peer_on_tailscale_adapter() => Assert.Equal(Server.Trust.Tailscale, C("100.101.102.103", "100.64.5.6"));
    [Fact] public void Cgnat_peer_on_another_adapter_is_untrusted() => Assert.Equal(Server.Trust.Untrusted, C("100.70.0.9", "100.70.0.1"));
    [Fact] public void Non_tailnet_peer_on_tailscale_adapter_is_untrusted() => Assert.Equal(Server.Trust.Untrusted, C("100.101.102.103", "8.8.8.8"));
    [Fact] public void Home_peer_on_private_network() => Assert.Equal(Server.Trust.HomeLan, C("192.168.1.10", "192.168.1.20"));
    [Fact] public void Office_peer_on_domain_network() => Assert.Equal(Server.Trust.HomeLan, C("172.16.0.2", "172.16.0.9"));
    [Fact] public void Cafe_peer_on_public_network_is_untrusted() => Assert.Equal(Server.Trust.Untrusted, C("10.0.0.5", "10.0.0.7"));
    [Fact] public void Unknown_profile_fails_closed() => Assert.Equal(Server.Trust.Untrusted, C("192.168.50.2", "192.168.50.3"));
    [Fact] public void Internet_peer_through_port_forward_is_untrusted() => Assert.Equal(Server.Trust.Untrusted, C("192.168.1.10", "203.0.113.7"));
    [Fact] public void Unknown_adapter_is_untrusted() => Assert.Equal(Server.Trust.Untrusted, C("192.168.99.1", "192.168.99.2"));
    [Fact] public void Ipv4_mapped_addresses_are_normalised() => Assert.Equal(Server.Trust.HomeLan, C("::ffff:192.168.1.10", "::ffff:192.168.1.20"));

    [Fact]
    public void System_lookup_finds_loopback_free_adapters_and_classifies_this_pc()
    {
        using var lookup = new SystemAdapterLookup(null);
        var any = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (any == null) return; // no network on this machine
        var adapter = lookup.AdapterFor(any);
        Assert.NotNull(adapter);
        Assert.Equal(NetworkProfile.Private, adapter.Profile);
    }

    [Fact]
    public async Task Untrusted_plain_ftp_login_is_refused_when_tls_required()
    {
        await using var s = await TestServer.StartAsync(o => { o.Trust = new NetworkTrust(new FakeAdapters([])) { TreatLoopbackAsLocal = false }; o.AcceptFrom = AcceptFrom.Anywhere; });
        await using var c = new AsyncFtpClient("127.0.0.1", TestServer.User, TestServer.Pass, s.Port);
        c.Config.EncryptionMode = FtpEncryptionMode.None;
        await Assert.ThrowsAnyAsync<FtpException>(() => c.Connect());
    }

    private static NetworkTrust NothingTrusted() => new(new FakeAdapters([])) { TreatLoopbackAsLocal = false };

    [Fact]
    public async Task Untrusted_connection_is_refused_before_the_greeting_by_default()
    {
        await using var s = await TestServer.StartAsync(o => o.Trust = NothingTrusted());
        var log = new List<string>();
        s.Server.Activity += m => { lock (log) log.Add(m); };
        var (c, greeting) = await RawFtp.ConnectAsync(s.Port);
        using var _ = c;
        Assert.StartsWith("421", greeting);
        Assert.Contains("home network", greeting);
        lock (log) Assert.Contains(log, l => l.StartsWith("Refused") && l.Contains("untrusted"));
    }

    [Fact]
    public async Task Anywhere_accepts_untrusted_but_still_requires_tls()
    {
        await using var s = await TestServer.StartAsync(o => { o.Trust = NothingTrusted(); o.AcceptFrom = AcceptFrom.Anywhere; });
        var (c, greeting) = await RawFtp.ConnectAsync(s.Port);
        using var _ = c;
        Assert.StartsWith("220", greeting);
        Assert.StartsWith("5", await c.SendAsync("USER ali")); // TLS first
    }

    [Fact]
    public void Default_is_trusted_only() => Assert.Equal(AcceptFrom.Trusted, new FtpServerOptions().AcceptFrom);

    private static System.Net.IPAddress? AnyLocalIpv4() => System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
        .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));

    [Fact]
    public void Profiles_are_read_fresh_on_every_rebuild_and_rebuilt_within_five_seconds()
    {
        if (AnyLocalIpv4() is not { } ip) return;
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var profile = NetworkProfile.Private;
        var snapshots = 0;
        using var lookup = new SystemAdapterLookup(() => { snapshots++; return new AllAdapters(profile); }, time);
        Assert.Equal(NetworkProfile.Private, lookup.AdapterFor(ip)!.Profile);
        Assert.Equal(1, snapshots); // one snapshot for the whole rebuild

        profile = NetworkProfile.Public;  // café Wi-Fi joined
        lookup.Invalidate();              // what the address-change event does
        Assert.Equal(NetworkProfile.Public, lookup.AdapterFor(ip)!.Profile);

        profile = NetworkProfile.Private; // profile flipped without an address change
        time.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(NetworkProfile.Private, lookup.AdapterFor(ip)!.Profile);
    }

    private sealed class AllAdapters(NetworkProfile p) : IReadOnlyDictionary<string, NetworkProfile>
    {
        public NetworkProfile this[string key] => p;
        public IEnumerable<string> Keys => [];
        public IEnumerable<NetworkProfile> Values => [];
        public int Count => 0;
        public bool ContainsKey(string key) => true;
        public bool TryGetValue(string key, out NetworkProfile value) { value = p; return true; }
        public IEnumerator<KeyValuePair<string, NetworkProfile>> GetEnumerator() => Enumerable.Empty<KeyValuePair<string, NetworkProfile>>().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ThrowingAdapters : IAdapterLookup
    {
        public AdapterInfo? AdapterFor(IPAddress local) => throw new InvalidOperationException("adapter vanished");
    }

    [Fact]
    public async Task A_failing_trust_check_refuses_the_client_and_keeps_the_server_accepting()
    {
        await using var s = await TestServer.StartAsync(o => o.Trust = new NetworkTrust(new ThrowingAdapters()) { TreatLoopbackAsLocal = false });
        for (var i = 0; i < 2; i++)
        {
            var (c, greeting) = await RawFtp.ConnectAsync(s.Port).WaitAsync(TimeSpan.FromSeconds(5));
            using var _ = c;
            Assert.StartsWith("421", greeting);
        }
    }
}
