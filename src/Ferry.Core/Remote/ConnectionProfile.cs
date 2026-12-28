namespace Ferry.Core.Remote;

public enum Protocol { Ftp, FtpsExplicit, FtpsImplicit, Sftp }

/// <summary>Everything needed to open a connection. Password is attached at runtime from the secret store.</summary>
public sealed record ConnectionProfile(
    string Host,
    int Port,
    Protocol Protocol,
    string User,
    string? Password = null,
    string? PrivateKeyPath = null,
    string? PinnedFingerprint = null,
    int MaxConnections = 2)
{
    /// <summary>A paired device's further addresses, tried in order after <see cref="Host"/>. Not null = paired: the pinned
    /// certificate alone says which machine is the right one, and nobody is asked to trust another.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string>? OtherHosts { get; init; }

    public static int DefaultPort(Protocol p) => p switch
    {
        Protocol.Sftp => 22,
        Protocol.FtpsImplicit => 990,
        _ => 21,
    };
}
