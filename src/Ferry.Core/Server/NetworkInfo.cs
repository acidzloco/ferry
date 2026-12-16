using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Ferry.Core.Server;

/// <summary>Addresses to show the user so other devices know where to connect.</summary>
public static class NetworkInfo
{
    public static IReadOnlyList<IPAddress> LanAddresses() => Ipv4Addresses()
        .Where(ip => NetworkClassifier.IsLan(ip) && !NetworkClassifier.IsTailscale(ip) && !IPAddress.IsLoopback(ip))
        .ToList();

    public static IPAddress? TailscaleAddress() => Ipv4Addresses().FirstOrDefault(NetworkClassifier.IsTailscale);

    private static IEnumerable<IPAddress> Ipv4Addresses()
    {
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { yield break; }
        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork) yield return a.Address;
        }
    }
}
