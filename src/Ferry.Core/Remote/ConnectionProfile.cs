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
    public static int DefaultPort(Protocol p) => p switch
    {
        Protocol.Sftp => 22,
        Protocol.FtpsImplicit => 990,
        _ => 21,
    };
}
