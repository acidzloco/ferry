using System.Security.Cryptography;
using Ferry.Core.Server;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Ferry.Core.Remote;

/// <summary>SFTP client on top of SSH.NET, with host-key pinning (trust on first use).</summary>
public sealed class SftpRemote(ConnectionProfile profile, ICertificateTrust trust) : IRemoteFileSystem
{
    private SftpClient? _client;
    private string? _pinned = profile.PinnedFingerprint;

    public bool IsConnected => _client?.IsConnected == true;
    public string? Fingerprint { get; private set; }

    private SftpClient Client => _client ?? throw new InvalidOperationException("Not connected.");

    public static string HostKeyFingerprint(byte[] hostKey) => CertificateProvider.FormatFingerprint(SHA256.HashData(hostKey));

    public async Task ConnectAsync(CancellationToken ct)
    {
        var (ok, seen) = await TryConnectAsync(ct);
        if (ok) return;
        if (seen == null) throw new IOException($"Could not connect to {profile.Host}:{profile.Port}.");
        if (_pinned != null) throw new FingerprintMismatchException(profile.Host, _pinned, seen);
        if (!await trust.ConfirmUnknownAsync(profile.Host, seen))
            throw new SshConnectionException($"Host key of {profile.Host} was not trusted.");
        _pinned = seen;
        (ok, var again) = await TryConnectAsync(ct);
        if (!ok) throw again != null && again != seen
            ? new FingerprintMismatchException(profile.Host, seen, again)
            : new IOException($"Could not connect to {profile.Host}:{profile.Port}.");
    }

    private async Task<(bool Ok, string? Seen)> TryConnectAsync(CancellationToken ct)
    {
        DisposeClient();
        string? seen = null;
        var rejected = false;
        var client = new SftpClient(BuildConnectionInfo());
        client.HostKeyReceived += (_, e) =>
        {
            seen = HostKeyFingerprint(e.HostKey);
            e.CanTrust = _pinned != null && string.Equals(seen, _pinned, StringComparison.OrdinalIgnoreCase);
            rejected = !e.CanTrust;
        };
        try
        {
            await client.ConnectAsync(ct);
        }
        catch (Exception) when (rejected)
        {
            client.Dispose();
            return (false, seen);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        _client = client;
        Fingerprint = seen;
        return (true, seen);
    }

    private ConnectionInfo BuildConnectionInfo()
    {
        var methods = new List<AuthenticationMethod>();
        if (!string.IsNullOrEmpty(profile.PrivateKeyPath))
        {
            try
            {
                var key = string.IsNullOrEmpty(profile.Password)
                    ? new PrivateKeyFile(profile.PrivateKeyPath)
                    : new PrivateKeyFile(profile.PrivateKeyPath, profile.Password);
                methods.Add(new PrivateKeyAuthenticationMethod(profile.User, key));
            }
            catch (SshException e)
            {
                throw new IOException($"Cannot read key {profile.PrivateKeyPath}: {e.Message}. If it is a PuTTY .ppk key, convert it to OpenSSH format with PuTTYgen.", e);
            }
        }
        if (!string.IsNullOrEmpty(profile.Password))
            methods.Add(new PasswordAuthenticationMethod(profile.User, profile.Password));
        if (methods.Count == 0) methods.Add(new NoneAuthenticationMethod(profile.User));
        return new ConnectionInfo(profile.Host, profile.Port, profile.User, methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
    }

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct)
    {
        var list = new List<RemoteEntry>();
        await foreach (var f in Client.ListDirectoryAsync(path, ct))
        {
            if (f.Name is "." or "..") continue;
            list.Add(new RemoteEntry(f.Name, f.FullName, f.IsDirectory, f.IsDirectory ? 0 : f.Length,
                new DateTimeOffset(DateTime.SpecifyKind(f.LastWriteTimeUtc, DateTimeKind.Utc))));
        }
        return list;
    }

    public async Task<RemoteEntry?> StatAsync(string path, CancellationToken ct)
    {
        try
        {
            var a = await Client.GetAttributesAsync(path, ct);
            var name = path.TrimEnd('/');
            name = name.Length == 0 ? "/" : name[(name.LastIndexOf('/') + 1)..];
            return new RemoteEntry(name, path, a.IsDirectory, a.IsDirectory ? 0 : a.Size,
                new DateTimeOffset(DateTime.SpecifyKind(a.LastWriteTimeUtc, DateTimeKind.Utc)));
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    }

    public async Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct)
    {
        var s = await Client.OpenAsync(path, FileMode.Open, FileAccess.Read, ct);
        if (offset > 0) s.Seek(offset, SeekOrigin.Begin);
        return s;
    }

    public async Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct)
    {
        if (offset == 0) return await Client.OpenAsync(path, FileMode.Create, FileAccess.Write, ct);
        var s = await Client.OpenAsync(path, FileMode.OpenOrCreate, FileAccess.Write, ct);
        s.SetLength(offset);
        s.Seek(offset, SeekOrigin.Begin);
        return s;
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        // mkdir -p
        var current = path.StartsWith('/') ? "" : ".";
        foreach (var seg in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + seg;
            if (await StatAsync(current, ct) is { IsDirectory: true }) continue;
            await Client.CreateDirectoryAsync(current, ct);
        }
    }

    public Task RenameAsync(string from, string to, CancellationToken ct) => Client.RenameFileAsync(from, to, ct);

    public Task DeleteFileAsync(string path, CancellationToken ct) => Client.DeleteFileAsync(path, ct);

    public async Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct)
    {
        if (recursive)
        {
            foreach (var e in await ListAsync(path, ct))
            {
                if (e.IsDirectory) await DeleteDirectoryAsync(e.FullPath, true, ct);
                else await Client.DeleteFileAsync(e.FullPath, ct);
            }
        }
        await Client.DeleteDirectoryAsync(path, ct);
    }

    public ValueTask DisposeAsync()
    {
        DisposeClient();
        return ValueTask.CompletedTask;
    }

    private void DisposeClient()
    {
        if (_client == null) return;
        try { if (_client.IsConnected) _client.Disconnect(); } catch { /* best effort */ }
        _client.Dispose();
        _client = null;
    }
}
