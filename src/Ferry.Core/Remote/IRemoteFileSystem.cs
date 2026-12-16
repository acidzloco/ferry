namespace Ferry.Core.Remote;

/// <summary>Protocol-neutral view of a remote server. One instance = one connection.</summary>
public interface IRemoteFileSystem : IAsyncDisposable
{
    Task ConnectAsync(CancellationToken ct);
    bool IsConnected { get; }
    /// <summary>SHA-256 fingerprint of the server's TLS certificate / SSH host key once connected (null for plain FTP).</summary>
    string? Fingerprint { get; }
    Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct);
    /// <returns>null when the path does not exist.</returns>
    Task<RemoteEntry?> StatAsync(string path, CancellationToken ct);
    Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct);
    /// <summary>offset &gt; 0 resumes (keeps the first <paramref name="offset"/> bytes); offset == 0 truncates.</summary>
    Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct);
    Task CreateDirectoryAsync(string path, CancellationToken ct);
    Task RenameAsync(string from, string to, CancellationToken ct);
    Task DeleteFileAsync(string path, CancellationToken ct);
    Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct);
}
