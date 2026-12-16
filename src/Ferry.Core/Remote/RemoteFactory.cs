namespace Ferry.Core.Remote;

public static class RemoteFactory
{
    public static IRemoteFileSystem Create(ConnectionProfile profile, ICertificateTrust trust) => profile.Protocol switch
    {
        Protocol.Sftp => new SftpRemote(profile, trust),
        _ => new FtpRemote(profile, trust),
    };
}
