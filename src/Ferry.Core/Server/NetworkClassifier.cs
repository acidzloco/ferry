using System.Net;
using System.Net.Sockets;

namespace Ferry.Core.Server;

/// <summary>Decides whether a peer is "local" (home LAN, loopback, or Tailscale — already encrypted).</summary>
public static class NetworkClassifier
{
    public static bool IsLan(IPAddress ip)
    {
        ip = Normalize(ip);
        if (IPAddress.IsLoopback(ip)) return true;
        if (IsTailscale(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC; // fe80::/10, fc00::/7
        }
        return false;
    }

    public static bool IsTailscale(IPAddress ip)
    {
        ip = Normalize(ip);
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return b[0] == 100 && b[1] >= 64 && b[1] <= 127; // 100.64.0.0/10
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return b[0] == 0xFD && b[1] == 0x7A && b[2] == 0x11 && b[3] == 0x5C && b[4] == 0xA1 && b[5] == 0xE0; // fd7a:115c:a1e0::/48
        return false;
    }

    internal static IPAddress Normalize(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
}
