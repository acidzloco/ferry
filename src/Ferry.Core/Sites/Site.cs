using Ferry.Core.Remote;

namespace Ferry.Core.Sites;

/// <summary>What kind of device a site is. Set by the owner (or the PS5 preset), never guessed from name or port.</summary>
public enum SiteKind { PC, PS5, Phone, Other }

public static class SiteKinds
{
    /// <summary>Whether a Ferry remote-screen host can run there (a PC, or a phone since 0.13; not a PS5).</summary>
    public static bool HasScreen(SiteKind kind) => kind is not SiteKind.PS5;
}

/// <summary>A saved connection. The password lives in the platform secret store, never here.</summary>
public sealed record Site(Guid Id, string Name, ConnectionProfile ProfileWithoutSecret, string? Folder, string? LastRemotePath, string? LastLocalPath)
{
    public const int DefaultScreenPort = 2122;

    /// <summary>Remote screen port on this host (sites saved before remote screen load as 2122).</summary>
    public int ScreenPort { get; init; } = DefaultScreenPort;

    /// <summary>The device kind (sites saved before kinds existed load as a PC).</summary>
    public SiteKind Kind { get; init; } = SiteKind.PC;

    /// <summary>The paired device behind this site (ADR 0001; null = typed by hand).</summary>
    public string? DeviceId { get; init; }
    /// <summary>A paired device's other addresses, tried after the profile's own (home first, then Tailscale).</summary>
    public IReadOnlyList<string>? OtherHosts { get; init; }
    /// <summary>Every address it may be at, in the order they are tried.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> Hosts => [ProfileWithoutSecret.Host, .. OtherHosts ?? []];

    /// <summary>The host's remote-screen certificate, pinned on first accept. Separate from the FTP/SFTP pin: an SFTP
    /// host key is not a TLS certificate. Same canonical format (CertificateProvider.Fingerprint).</summary>
    public string? ScreenFingerprint { get; init; }
    /// <summary>The viewer's Mute for this site's screen sound (a new site starts unmuted).</summary>
    public bool ScreenMuted { get; init; }
    /// <summary>The viewer's sound level for this site's screen, 0–200 % (100 = as sent; Ferry.Screen's SoundGain
    /// clamps it). Sites saved before it existed load as 100.</summary>
    public int ScreenVolume { get; init; } = 100;

    public const string DefaultDropFolder = "/Ferry";
    /// <summary>Where files dropped on this device go (a PS5 uses <see cref="PushTarget"/>). They are only stored there.</summary>
    public string DropFolder { get; init; } = DefaultDropFolder;

    public const string DefaultPushTarget = "/data/ferry";

    /// <summary>PS5 sites: the PC folder whose files are pushed to the console (null = not set up yet).</summary>
    public string? StagingFolder { get; init; }
    /// <summary>PS5 sites: the console folder pushed files go to, keeping their subfolders.</summary>
    public string PushTarget { get; init; } = DefaultPushTarget;
    /// <summary>PS5 sites: whether Push runs (off by default).</summary>
    public bool PushEnabled { get; init; }
    /// <summary>PS5 sites: read each pushed file back and compare SHA-256 (slow; off by default).</summary>
    public bool PushVerifyReadBack { get; init; }

    /// <summary>AI helpers may use this site (off by default; needs <see cref="AiRemoteFolder"/>).</summary>
    public bool AiEnabled { get; init; }
    /// <summary>The folder on this site an AI is confined to ("/" only when the owner typed it).</summary>
    public string? AiRemoteFolder { get; init; }
}
