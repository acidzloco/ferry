using System.Net;
using Ferry.Core.Server;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Host;

public enum ScreenMode { Off, AskEveryTime, OnlyAllowedDevices }

/// <param name="MonitorIndex">null = all monitors.</param>
public sealed record ScreenScope(int? MonitorIndex)
{
    public static readonly ScreenScope AllMonitors = new((int?)null);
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
}

public enum Approval { AllowOnce, AlwaysAllow, Deny }

public interface IScreenApprover
{
    /// <summary>Ask the host user. Cancellation (timeout, host switched off) counts as Deny.</summary>
    Task<Approval> AskAsync(string deviceName, IPAddress ip, CancellationToken ct);
}

/// <param name="Sent">Frames sent.</param><param name="Acked">Frames the viewer confirmed.</param>
/// <param name="Dropped">Frames skipped because the viewer was behind.</param>
public sealed record ScreenStats(long Sent, long Acked, long Dropped, int Bitrate);

public sealed record ScreenSessionInfo(Guid Id, string Device, IPAddress Ip, DateTime SinceUtc);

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
    /// <summary>Connections from one address that have not signed in yet (the rest are closed at once).</summary>
    public int MaxPendingPerAddress { get; set; } = 3;
    /// <summary>Connections from all addresses that have not signed in yet.</summary>
    public int MaxPending { get; set; } = 8;
    /// <summary>A screen that can't be captured this long (locked, sign-in screen, monitor gone) ends the session.</summary>
    public TimeSpan UnavailableTimeout { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>Tell viewers that ask for it when the picture pauses (false only to model a Ferry 0.5 host in tests).</summary>
    public bool SendPaused { get; set; } = true;
}
