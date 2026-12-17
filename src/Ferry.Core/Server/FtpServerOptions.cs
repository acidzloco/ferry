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
    /// <summary>Decides which connections count as home/Tailscale (plain FTP allowed) and which do not.</summary>
    public NetworkTrust Trust { get; set; } = NetworkTrust.Default;
    /// <summary>Trusted (default): only this PC, home (Private/Domain) networks and Tailscale may connect. Anywhere: also
    /// the internet / public Wi-Fi (router port-forwarding) — those clients must still use TLS.</summary>
    public AcceptFrom AcceptFrom { get; set; } = AcceptFrom.Trusted;
    /// <summary>Where users' folders live (the PC's disks unless a platform supplies another).</summary>
    public Storage.IFileSystem FileSystem { get; set; } = Storage.LocalDiskFileSystem.Instance;
    /// <summary>Public IP to announce in PASV to clients outside the LAN (router port-forwarding). Null = the address the client connected to.</summary>
    public IPAddress? PassiveAddress { get; set; }
    /// <summary>A data transfer with no progress for this long is aborted (dropped Wi-Fi etc.).</summary>
    public TimeSpan DataTimeout { get; set; } = TimeSpan.FromSeconds(90);
    /// <summary>Time allowed to finish TLS and log in; unauthenticated sessions are closed after it.</summary>
    public TimeSpan LoginTimeout { get; set; } = TimeSpan.FromSeconds(60);
    public int MaxConnections { get; set; } = 50;
    public int MaxConnectionsPerIp { get; set; } = 10;
    /// <summary>Logged-in sessions one account may have at once (a client opens a few for parallel transfers).</summary>
    public int MaxSessionsPerUser { get; set; } = 8;
    /// <summary>Different addresses one account may be logged in from at once, so a shared login can't serve a crowd.</summary>
    public int MaxAddressesPerUser { get; set; } = 2;
    /// <summary>Where completed changes are recorded (who, when, path); null records nothing.</summary>
    public WriteLog? WriteLog { get; set; }
    /// <summary>The clock for login throttling (tests use a fake one).</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;
    /// <summary>Test aid: commands answered with 502, to emulate limited servers.</summary>
    internal HashSet<string> DisabledCommands { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public enum AcceptFrom { Trusted, Anywhere }
