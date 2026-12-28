using System.Net;
using System.Net.Sockets;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Viewer;

namespace Ferry.Screen.Tests;

/// <summary>A paired device's screen at home or over Tailscale.</summary>
public class ScreenRouteTests
{
    private sealed class Refuse : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprint) => throw new InvalidOperationException("nobody may be asked");
    }

    private static ScreenClient Client(ScreenHost host, DeviceIdentity key, string pin) =>
        new("127.0.0.1", host.Server.Port, pin, new Refuse(), key, "Pixel", otherHosts: ["127.0.0.2"]);

    private static async Task<(ScreenHost Host, DeviceIdentity Key)> StartAsync()
    {
        var host = await ScreenHost.StartAsync(o => o.BindAddress = IPAddress.Parse("127.0.0.2"));
        var key = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        host.Allowed.Add("Pixel", key.PublicKey);
        return (host, key);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_second_address_is_used_when_the_first_is_dead_or_silent(bool silent)
    {
        var (host, key) = await StartAsync();
        await using var _ = host;
        var other = new TcpListener(IPAddress.Loopback, host.Server.Port);
        if (silent) other.Start();
        try
        {
            await using var client = Client(host, key, host.Fingerprint);
            var config = await client.ConnectAsync(ScreenCredentials.None, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("h264", config.Codec);
        }
        finally { other.Stop(); }
    }

    [Fact]
    public async Task A_stranger_is_never_offered_for_trust()
    {
        var (host, key) = await StartAsync();
        await using var _ = host;
        await using var client = Client(host, key, new string('0', 95));
        await Assert.ThrowsAsync<NotThatDeviceException>(() => client.ConnectAsync(ScreenCredentials.None, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Empty(host.Approver.Asked);
    }
}
