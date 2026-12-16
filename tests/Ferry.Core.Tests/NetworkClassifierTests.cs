using System.Net;
using Ferry.Core.Server;

namespace Ferry.Core.Tests;

public class NetworkClassifierTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.20.0.1", true)]
    [InlineData("192.168.1.50", true)]
    [InlineData("100.101.102.103", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("::ffff:192.168.1.5", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.63.255.255", false)]
    [InlineData("2001:4860::1", false)]
    public void IsLan(string ip, bool expected) => Assert.Equal(expected, NetworkClassifier.IsLan(IPAddress.Parse(ip)));

    [Fact] public void Tailscale_cgnat_detected() => Assert.True(NetworkClassifier.IsTailscale(IPAddress.Parse("100.64.0.1")));
    [Fact] public void Home_lan_is_not_tailscale() => Assert.False(NetworkClassifier.IsTailscale(IPAddress.Parse("192.168.1.1")));
    [Fact] public void Tailscale_ipv6_detected() => Assert.True(NetworkClassifier.IsTailscale(IPAddress.Parse("fd7a:115c:a1e0::1")));
}
