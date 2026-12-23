using System.Net;
using System.Text;

namespace Ferry.Core.Discovery;

/// <summary>The DNS-SD service a Ferry host advertises: <c>_ferry._tcp.local</c> (RFC 6763).</summary>
public static class FerryService
{
    public const string Type = "_ferry._tcp.local";
    public const string Root = "local";
    public const uint DefaultTtl = 120;

    /// <summary>Makes one DNS label out of a display name: letters/digits and '-', spaces become '-', at most 63 bytes.
    /// An empty or all-dash result becomes "ferry".</summary>
    public static string SanitizeLabel(string? name)
    {
        var s = (name ?? "").Trim();
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            var ok = char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_';
            sb.Append(ok ? ch : '-');
            if (Encoding.UTF8.GetByteCount(sb.ToString()) > 63) break;
        }
        var label = sb.ToString().Trim('-');
        while (Encoding.UTF8.GetByteCount(label) > 63) label = label[..^1];
        if (label.Length == 0) label = "ferry";
        if (char.IsAsciiDigit(label[0])) label = "f" + label[..Math.Min(label.Length, 62)];
        return label;
    }

    /// <summary>Instance name inside the service type, e.g. <c>Deskop._ferry._tcp.local</c>. A duplicate gets "-2", "-3"…</summary>
    public static string InstanceName(string label, int duplicate = 1)
    {
        var suffix = duplicate > 1 ? "-" + duplicate : "";
        var room = 63 - Encoding.UTF8.GetByteCount(suffix);
        var l = label;
        while (Encoding.UTF8.GetByteCount(l) > room) l = l[..^1];
        return l + suffix + "." + Type;
    }
}

/// <summary>What one host announces for <c>_ferry._tcp</c>. Ports and identity come from the running app, not from settings.</summary>
public sealed record MdnsAdvertisement(
    string InstanceLabel,
    string HostLabel,
    IReadOnlyList<IPAddress> Addresses,
    ushort FtpPort,
    ushort ScreenPort,
    string DeviceId,
    string DisplayName)
{
    /// <summary>The pairing port while the owner has "Add device" open; 0 = not announced.</summary>
    public ushort PairPort { get; init; }

    public string InstanceName => FerryService.InstanceName(InstanceLabel);
    public string HostName => HostLabel + "." + FerryService.Root;

    /// <summary>Port in the SRV record: the FTP port when the host shares files, else the screen port (a phone that only
    /// shares its screen); the TXT records always carry the real per-service ports (<c>ftp=</c>, <c>screen=</c>).</summary>
    public ushort SrvPort => FtpPort > 0 ? FtpPort : ScreenPort;

    /// <summary>Every record of the advertisement: PTR, SRV, TXT and one A per IPv4 address.</summary>
    public IReadOnlyList<DnsRecord> Records(uint ttl = FerryService.DefaultTtl)
    {
        var txt = new List<string> { "v=1", "id=" + DeviceId, "ftp=" + FtpPort, "screen=" + ScreenPort };
        if (PairPort > 0) txt.Add("pair=" + PairPort);
        var name = DisplayName.Trim();
        while (Encoding.UTF8.GetByteCount(name) > 64) name = name[..^1];
        if (name.Length > 0) txt.Add("name=" + name);
        var list = new List<DnsRecord>
        {
            new PtrRecord(FerryService.Type, InstanceName, ttl),
            new SrvRecord(InstanceName, 0, 0, SrvPort, HostName, ttl),
            new TxtRecord(InstanceName, txt, ttl),
        };
        foreach (var a in Addresses)
        {
            if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) list.Add(new ARecord(HostName, a, ttl));
        }
        return list;
    }
}
