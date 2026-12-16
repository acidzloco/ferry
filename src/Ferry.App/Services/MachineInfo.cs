using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Ferry.App.Services;

/// <summary>This PC as the Overview shows it: name, system, graphics card, Tailscale and LAN addresses.</summary>
public sealed record MachineInfo(string Name, string Os, string? Gpu, string? TailscaleIp, string? LanIp)
{
    /// <param name="gpu">The graphics card's name (from the platform head; null when unknown).</param>
    public static MachineInfo Detect(Func<string?>? gpu = null)
    {
        var (tailscale, lan) = PickAddresses(LocalAddresses());
        string? card = null;
        try { card = gpu?.Invoke(); } catch { /* optional detail */ }
        return new MachineInfo(Environment.MachineName, OsName(), card, tailscale, lan);
    }

    /// <summary>Tailscale = 100.64.0.0/10. LAN = private IPv4, preferring 192.168.x, then 10.x, then 172.16-31.x
    /// (usually Hyper-V/WSL switches).</summary>
    /// <summary>This PC's addresses right now (reads the adapters; call off the UI thread).</summary>
    public static (string? Tailscale, string? Lan) CurrentAddresses() => PickAddresses(LocalAddresses());

    public static (string? Tailscale, string? Lan) PickAddresses(IEnumerable<IPAddress> addresses)
    {
        var v4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.GetAddressBytes()).ToList();
        var tailscale = v4.FirstOrDefault(b => b[0] == 100 && (b[1] & 0xC0) == 64);
        byte[]? lan = v4.FirstOrDefault(b => b[0] == 192 && b[1] == 168)
            ?? v4.FirstOrDefault(b => b[0] == 10)
            ?? v4.FirstOrDefault(b => b[0] == 172 && b[1] is >= 16 and <= 31);
        return (tailscale == null ? null : new IPAddress(tailscale).ToString(), lan == null ? null : new IPAddress(lan).ToString());
    }

    private static IEnumerable<IPAddress> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address))
                .ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    private static string OsName()
    {
        if (OperatingSystem.IsWindows())
            return Environment.OSVersion.Version.Build >= 22000 ? "Windows 11" : "Windows 10";
        return RuntimeInformation.OSDescription;
    }
}
