using System.Net;
using Ferry.Core.Server;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Host;

public enum ScreenMode { Off, AskEveryTime, OnlyAllowedDevices }

/// <param name="MonitorIndex">null = all monitors (unless <paramref name="WindowHandle"/> is set).</param>
/// <param name="WindowHandle">non-null = capture this specific desktop app window (HWND).</param>
public sealed record ScreenScope(int? MonitorIndex, long? WindowHandle = null)
{
    public static readonly ScreenScope AllMonitors = new((int?)null);

    public static ScreenScope ForWindow(long windowHandle) => new(null, windowHandle);

    public CaptureSourceKind Kind => WindowHandle != null ? CaptureSourceKind.Window : CaptureSourceKind.Monitor;

    /// <summary>Stable key for shared encoder fan-out ("monitor:all", "monitor:0", "window:12345").</summary>
    public string SourceId => WindowHandle is { } h ? $"window:{h}" : MonitorIndex is { } m ? $"monitor:{m}" : "monitor:all";

    public static bool TryParseSourceId(string? sourceId, out ScreenScope scope)
    {
        scope = AllMonitors;
        if (string.IsNullOrWhiteSpace(sourceId)) return false;
        if (string.Equals(sourceId, "monitor:all", StringComparison.OrdinalIgnoreCase))
        {
            scope = AllMonitors;
            return true;
        }
        if (sourceId.StartsWith("monitor:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(sourceId.AsSpan("monitor:".Length), out var idx) && idx >= 0)
        {
            scope = new ScreenScope(idx);
            return true;
        }
        if (sourceId.StartsWith("window:", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(sourceId.AsSpan("window:".Length), out var hwnd) && hwnd > 0)
        {
            scope = ForWindow(hwnd);
            return true;
        }
        return false;
    }
}

public sealed record EncodedFrame(long PtsMs, bool Key, ReadOnlyMemory<byte> Data);

/// <summary>Capture + encode for one session. Made fresh per session; nothing runs before Start.</summary>
public interface IScreenSource
{
    VideoConfig Start(ScreenScope scope, int maxBitrate);
    /// <summary>The next encoded frame; null when the screen is unavailable right now (locked, changing).</summary>
    ValueTask<EncodedFrame?> NextAsync(CancellationToken ct);
    void RequestKeyframe();
    void SetBitrate(int bps);
    /// <summary>Releases capture and encoder. Final.</summary>
    void Stop();

    /// <summary>The host's own desktop isn't showing (locked, UAC, sign-in): sound stops at once. Missing frames alone stop
    /// it only after <see cref="ScreenServer.SoundPauseGrace"/> (one can be an encoder hiccup). Sources that can't tell say
    /// false.</summary>
    bool ScreenLocked => false;

    /// <summary>True when a captured app window has been closed on the host so viewers can auto-fallback to All monitors.</summary>
    bool SourceClosed => false;
}

/// <param name="PtsMs">Ms since this source's <see cref="IAudioSource.Start"/> at the packet's first sample.</param>
/// <param name="Data">One Opus packet (20 ms, 48 kHz stereo).</param>
public sealed record EncodedAudio(long PtsMs, ReadOnlyMemory<byte> Data);

/// <summary>What this PC plays (never a microphone), as Opus packets. Made fresh each time sound starts; nothing is
/// captured before <see cref="Start"/>.</summary>
public interface IAudioSource
{
    void Start();
    /// <summary>The next packet; simply waits while nothing plays.</summary>
    ValueTask<EncodedAudio> NextAsync(CancellationToken ct);
    /// <summary>Releases the capture. Final.</summary>
    void Stop();
    /// <summary>The default output device changed and capture moved to it (the format on the wire is unchanged).</summary>
    event Action<string>? DeviceChanged;
    /// <summary>Sound can't be captured (e.g. "no output device"); the picture is unaffected.</summary>
    event Action<string>? Unavailable;
    /// <summary>Ignore the host's software volume slider when capturing (off by default).</summary>
    bool FullLevel { get => false; set { } }
}

public enum Approval { AllowOnce, AlwaysAllow, Deny }

/// <summary>Who is asking to view the screen, as far as the host can verify it (never just what the viewer says).</summary>
/// <param name="DeviceName">The name the viewer sent (self-reported, already cleaned).</param>
/// <param name="StoredName">The name saved for this device's key when the owner chose "Always allow" before;
/// null = not a paired device (then <paramref name="DeviceName"/> is all there is).</param>
/// <param name="SignIn">How it signed in: "key" (its paired device key), "password" (a Ferry user) or "code" (a
/// one-time share code).</param>
/// <param name="User">The Ferry user name, for a password sign-in.</param>
public sealed record ScreenApprovalRequest(string DeviceName, string? StoredName, string SignIn, string? User, IPAddress Ip, bool WithSound);

public interface IScreenApprover
{
    /// <summary>Ask the host user. Cancellation (timeout, host switched off) counts as Deny.</summary>
    Task<Approval> AskAsync(ScreenApprovalRequest request, CancellationToken ct);
}

/// <param name="Sent">Frames sent.</param><param name="Acked">Frames the viewer confirmed.</param>
/// <param name="Dropped">Frames skipped because the viewer was behind.</param>
public sealed record ScreenStats(long Sent, long Acked, long Dropped, int Bitrate);

public sealed record ScreenSessionInfo(Guid Id, string Device, IPAddress Ip, DateTime SinceUtc);

/// <summary>One viewer for the host's list: can it be given control, and does it have it.</summary>
public sealed record ScreenViewer(ScreenSessionInfo Session, bool CanControl, bool HasControl);

public sealed class ScreenServerOptions
{
    public int Port { get; set; } = 2122;
    public IPAddress BindAddress { get; set; } = IPAddress.Any;
    public ScreenMode Mode { get; set; } = ScreenMode.Off;
    /// <summary>Only Local / Tailscale / HomeLan may connect — always, whatever the FTP server's AcceptFrom says.</summary>
    public NetworkTrust Trust { get; set; } = NetworkTrust.Default;
    public TimeSpan ApprovalTimeout { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>A viewer that sends nothing (acks, heartbeats) for this long is dropped.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public ScreenScope Scope { get; set; } = ScreenScope.AllMonitors;
    public int MaxBitrate { get; set; } = 4_000_000;
    /// <summary>The adaptive rate never goes below this (a phone on Wi-Fi: at the old 1 Mbit/s floor its encoder
    /// dropped to a few fps and the picture froze blocky).</summary>
    public int MinBitrate { get; set; } = 1_000_000;
    /// <summary>Connections from one address that have not signed in yet (the rest are closed at once).</summary>
    public int MaxPendingPerAddress { get; set; } = 3;
    /// <summary>Connections from all addresses that have not signed in yet.</summary>
    public int MaxPending { get; set; } = 8;
    /// <summary>A screen that can't be captured this long (locked, sign-in screen, monitor gone) ends the session.</summary>
    public TimeSpan UnavailableTimeout { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>Tell viewers that ask for it when the picture pauses (false only to model a Ferry 0.5 host in tests).</summary>
    public bool SendPaused { get; set; } = true;
    /// <summary>Share what this PC plays with viewers that can play it. Off by default; read live during a session.</summary>
    public bool ShareSound { get; set; }
    /// <summary>Divide captured software-volume audio by the host's master volume scalar so viewers get full level. Off by default; read live.</summary>
    public bool SendFullSoundLevel { get; set; }
    /// <summary>False only to model a host from before sound in tests.</summary>
    public bool SendAudio { get; set; } = true;
    /// <summary>"Viewer may choose monitor": a viewer may pick a monitor while <see cref="Scope"/> is all monitors (the
    /// host's own choice is the upper bound). Read live; change it through <see cref="ScreenServer.SetViewerMayChooseMonitor"/>.</summary>
    public bool ViewerMayChooseMonitor { get; set; }
    /// <summary>False only to model a host from before the monitor picker in tests.</summary>
    public bool SendMonitors { get; set; } = true;
    /// <summary>False only to model a host from before input control in tests.</summary>
    public bool SendControl { get; set; } = true;
    /// <summary>False only to model a host from before per-window capture in tests.</summary>
    public bool SendWindows { get; set; } = true;
    /// <summary>Maximum concurrent streaming viewers (1..8). Default 1 for compatibility; the desktop app uses 8.</summary>
    public int MaxConcurrentViewers { get; set; } = 1;
    /// <summary>Auto-allow control on connect for paired devices in AllowedDevices (unattended access; off by default).</summary>
    public bool AutoAllowControlForAllowedDevices { get; set; }
}
