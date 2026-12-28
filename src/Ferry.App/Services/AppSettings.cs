using System.Net;
using Ferry.Core.Server;
using Ferry.Core.Transfer;
using Ferry.Screen.Host;

namespace Ferry.App.Services;

public sealed class AppSettings
{
    public int Parallelism { get; set; } = 2;
    public ConflictAction DefaultConflict { get; set; } = ConflictAction.Ask;
    public string Theme { get; set; } = "Dark";
    public string? LastLocalPath { get; set; }
    /// <summary>X hides Ferry to the tray while the server or transfers are running.</summary>
    public bool CloseToTray { get; set; } = true;
    public bool TrayNoticeShown { get; set; }
    /// <summary>Start Ferry hidden in the tray when Windows signs in (the server starts too).</summary>
    public bool StartWithWindows { get; set; }
    public ServerSettings Server { get; set; } = new();
    public ScreenSettings Screen { get; set; } = new();
    public AiSettings Ai { get; set; } = new();
    /// <summary>Which installed app a PS5 card's Play starts (stored by name, like the screen mode).</summary>
    public Ps5Launcher Ps5PlayApp { get; set; } = Ps5Launcher.Auto;
}

/// <summary>The PS5 remote-play apps Ferry can start. Auto = chiaki-ng, then PXPlay, then PS Remote Play; Orbit Play
/// is opt-in only and used automatically just when it is the only one installed.</summary>
public enum Ps5Launcher { Auto, ChiakiNg, OrbitPlay, PxPlay, PsRemotePlay }

/// <summary>AI helpers (MCP): off by default, and reach starts empty — no folders until the owner adds one.</summary>
public sealed class AiSettings
{
    public bool Enabled { get; set; }
    /// <summary>Local folders an AI may list; each new one is read-only.</summary>
    public List<Ferry.Core.Ai.AiFolder> Folders { get; set; } = [];
}

/// <summary>Remote screen (host side). The share code is never stored: it lives only in memory.</summary>
public sealed class ScreenSettings
{
    public ScreenMode Mode { get; set; } = ScreenMode.Off;
    public int Port { get; set; } = 2122;
    /// <summary>Null = all monitors; otherwise the 0-based monitor shared.</summary>
    public int? MonitorIndex { get; set; }
    /// <summary>Viewers also hear what this PC plays (loopback of the output device, never the microphone). Off by default.</summary>
    public bool ShareSound { get; set; }
    /// <summary>Compensate for Windows software volume when sharing sound, so viewers hear full level. Off by default.</summary>
    public bool SendFullSoundLevel { get; set; }
    /// <summary>A viewer may pick which monitor it sees, while this PC shares all monitors. Off by default.
    /// (Input control is never saved: it is allowed per session only.)</summary>
    public bool ViewerMayChooseMonitor { get; set; }
    /// <summary>Auto-allow input for paired devices in AllowedDevices on reconnect (unattended access; off by default).</summary>
    public bool AutoAllowInput { get; set; }
    /// <summary>Maximum concurrent devices viewing this PC's screen or app windows (1–2; default 2; a larger saved number counts as 2).</summary>
    public int MaxConcurrentViewers { get; set; } = Ferry.Screen.Protocol.ScreenProtocol.MaxConcurrentViewers;
}

public sealed class ServerSettings
{
    public int Port { get; set; } = 2121;
    public int PassiveFirst { get; set; } = 40000;
    public int PassiveLast { get; set; } = 40100;
    /// <summary>Public IP for PASV when using router port-forwarding (optional).</summary>
    public string? PassiveAddress { get; set; }
    public bool RequireTlsForNonLan { get; set; } = true;
    public bool StartWithApp { get; set; }
    /// <summary>Default folder for new server users.</summary>
    public string? ShareFolder { get; set; }
    /// <summary>Trusted: only this PC, home networks and Tailscale. Anywhere: also port-forwarded internet clients (TLS required).
    /// Set in settings.json only.</summary>
    public AcceptFrom AcceptFrom { get; set; } = AcceptFrom.Trusted;

    public FtpServerOptions ToOptions() => new()
    {
        Port = Port,
        PassiveFirst = PassiveFirst,
        PassiveLast = PassiveLast,
        PassiveAddress = IPAddress.TryParse(PassiveAddress, out var ip) ? ip : null,
        RequireTlsForNonLan = RequireTlsForNonLan,
        AcceptFrom = AcceptFrom,
    };
}
