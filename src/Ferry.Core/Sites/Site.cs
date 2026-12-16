using Ferry.Core.Remote;

namespace Ferry.Core.Sites;

/// <summary>A saved connection. The password lives in the platform secret store, never here.</summary>
public sealed record Site(Guid Id, string Name, ConnectionProfile ProfileWithoutSecret, string? Folder, string? LastRemotePath, string? LastLocalPath)
{
    public const int DefaultScreenPort = 2122;

    /// <summary>Remote screen port on this host (sites saved before remote screen load as 2122).</summary>
    public int ScreenPort { get; init; } = DefaultScreenPort;

    /// <summary>The host's remote-screen certificate, pinned on first accept. Separate from the FTP/SFTP pin: an SFTP
    /// host key is not a TLS certificate. Same canonical format (CertificateProvider.Fingerprint).</summary>
    public string? ScreenFingerprint { get; init; }
}
