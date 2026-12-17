using Ferry.Core.Remote;

namespace Ferry.Core.Push;

/// <summary>
/// The connection a push uses: before the first write into a folder it makes sure that folder exists on the PS5
/// (one MKD, parents included), and it turns the PS5's refusals into typed errors — login (530/534) →
/// <see cref="LoginRefusedException"/>, folder can't be made or STOR refused at the start of a file →
/// <see cref="TargetFolderProblemException"/>. Errors in the middle of a file pass through unchanged (normal retries).
/// </summary>
internal sealed class PushRemote(IRemoteFileSystem inner) : IRemoteFileSystem
{
    private readonly HashSet<string> _foldersChecked = new(StringComparer.Ordinal);

    public bool IsConnected => inner.IsConnected;
    public string? Fingerprint => inner.Fingerprint;

    public async Task ConnectAsync(CancellationToken ct)
    {
        try { await inner.ConnectAsync(ct); }
        catch (Exception e) when (FtpReplies.Of(e, "530", "534") is { } reply) { throw new LoginRefusedException(reply, e); }
    }

    public async Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct)
    {
        var parent = Parent(path);
        if (parent != "/" && !_foldersChecked.Contains(parent))
        {
            var existing = await inner.StatAsync(parent, ct);
            if (existing == null)
            {
                try { await inner.CreateDirectoryAsync(parent, ct); }
                catch (Exception e) when (FtpReplies.Of(e) is { } reply) { throw new TargetFolderProblemException(reply, e); }
            }
            else if (!existing.IsDirectory)
            {
                throw new TargetFolderProblemException($"{parent} is a file on the PS5", null);
            }
            _foldersChecked.Add(parent);
        }
        try { return await inner.OpenWriteAsync(path, offset, ct); }
        catch (Exception e) when (FtpReplies.Of(e, "550", "553") is { } reply) { throw new TargetFolderProblemException(reply, e); }
    }

    private static string Parent(string path)
    {
        var i = path.TrimEnd('/').LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    public Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct) => inner.ListAsync(path, ct);
    public Task<RemoteEntry?> StatAsync(string path, CancellationToken ct) => inner.StatAsync(path, ct);
    public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) => inner.OpenReadAsync(path, offset, ct);
    public Task CreateDirectoryAsync(string path, CancellationToken ct) => inner.CreateDirectoryAsync(path, ct);
    public Task RenameAsync(string from, string to, CancellationToken ct) => inner.RenameAsync(from, to, ct);
    public Task DeleteFileAsync(string path, CancellationToken ct) => inner.DeleteFileAsync(path, ct);
    public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct) => inner.DeleteDirectoryAsync(path, recursive, ct);
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
