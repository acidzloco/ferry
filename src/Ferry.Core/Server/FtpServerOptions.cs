using System.Net;

namespace Ferry.Core.Server;

public sealed class FtpServerOptions
{
    public int Port { get; set; } = 2121;
    // Below the dynamic range (49152+) where Windows/Hyper-V reserve ports.
    public int PassiveFirst { get; set; } = 40000;
    public int PassiveLast { get; set; } = 40100;
    /// <summary>Clients outside LAN/Tailscale must use TLS before logging in.</summary>
    public bool RequireTlsForNonLan { get; set; } = true;
    public bool AllowImplicitTls { get; set; }
    public int ImplicitTlsPort { get; set; } = 990;
    /// <summary>Emulates old homebrew servers (e.g. PS5 ftpsrv): no MLSD/MLST/EPSV. Used to test client compatibility.</summary>
    public bool LegacyMode { get; set; }
    public IPAddress BindAddress { get; set; } = IPAddress.Any;
}
