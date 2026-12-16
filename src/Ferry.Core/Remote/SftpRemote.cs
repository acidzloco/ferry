namespace Ferry.Core.Remote;

/// <summary>SFTP via SSH.NET. Implemented in Task 11.</summary>
public sealed class SftpRemote(ConnectionProfile profile, ICertificateTrust trust) : IRemoteFileSystem
{
    private readonly ConnectionProfile _profile = profile;
    private readonly ICertificateTrust _trust = trust;
    public bool IsConnected => false;
    public string? Fingerprint => null;
    public Task ConnectAsync(CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct) => throw new NotImplementedException();
    public Task<RemoteEntry?> StatAsync(string path, CancellationToken ct) => throw new NotImplementedException();
    public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) => throw new NotImplementedException();
    public Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct) => throw new NotImplementedException();
    public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw new NotImplementedException();
    public Task RenameAsync(string from, string to, CancellationToken ct) => throw new NotImplementedException();
    public Task DeleteFileAsync(string path, CancellationToken ct) => throw new NotImplementedException();
    public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct) => throw new NotImplementedException();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
