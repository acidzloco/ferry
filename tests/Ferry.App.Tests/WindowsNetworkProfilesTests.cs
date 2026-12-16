using System.Net.NetworkInformation;
using Ferry.Core.Server;
using Ferry.Desktop;

namespace Ferry.App.Tests;

public class WindowsNetworkProfilesTests
{
    [Fact]
    public void Connected_adapters_have_a_known_profile()
    {
        var map = WindowsNetworkProfiles.Snapshot();
        var connected = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.Id)
            .Where(map.ContainsKey)
            .ToList();
        Assert.NotEmpty(connected); // this PC is on at least one network Windows knows
        Assert.All(connected, id => Assert.Contains(map[id], new[] { NetworkProfile.Public, NetworkProfile.Private, NetworkProfile.Domain }));
    }

    [Fact]
    public void Unknown_adapter_is_unknown()
    {
        Assert.Equal(NetworkProfile.Unknown, WindowsNetworkProfiles.Provider()("{00000000-0000-0000-0000-000000000001}"));
    }
}
