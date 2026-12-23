using System.Security.Authentication;
using System.Text;
using Ferry.Core.Server;
using FluentFTP;
using FluentFTP.Exceptions;

namespace Ferry.Core.Remote;

/// <summary>FTP / FTPS client on top of FluentFTP, with certificate pinning (trust on first use).</summary>
public sealed class FtpRemote(ConnectionProfile profile, ICertificateTrust trust) : IRemoteFileSystem
{
    private AsyncFtpClient? _client;
    private string? _pinned = profile.PinnedFingerprint;

    public bool IsConnected => _client?.IsConnected == true;
    public string? Fingerprint { get; private set; }

    private AsyncFtpClient Client => _client ?? throw new InvalidOperationException("Not connected.");

    /// <summary>The address in use (a paired device may have several).</summary>
    public string Host { get; private set; } = profile.Host;

    public async Task ConnectAsync(CancellationToken ct)
    {
        if (profile.OtherHosts is not { } others || _pinned == null)
        {
            await ConnectToHostAsync(ct);
            return;
        }
        await Route.ConnectAsync([profile.Host, .. others], profile.Port, profile.Protocol != Protocol.FtpsImplicit, async (host, t) =>
        {
            Host = host;
            await ConnectToHostAsync(t);
            return true;
        }, ct);
    }

    private async Task ConnectToHostAsync(CancellationToken ct)
    {
        var (ok, seen) = await TryConnectAsync(ct);
        if (ok) return;

        if (seen == null) throw new IOException($"Could not connect to {Host}:{profile.Port}.");
        if (_pinned != null) throw new FingerprintMismatchException(Host, _pinned, seen);

        // Unknown certificate: ask the user, then reconnect pinned to what they accepted.
        if (!await trust.ConfirmUnknownAsync(Host, seen))
            throw new AuthenticationException($"Certificate of {Host} was not trusted.");
        _pinned = seen;
        (ok, var again) = await TryConnectAsync(ct);
        if (!ok) throw again != null && again != seen
            ? new FingerprintMismatchException(Host, seen, again)
            : new IOException($"Could not connect to {Host}:{profile.Port}.");
    }

    /// <returns>ok, plus the certificate fingerprint seen when it was rejected.</returns>
    private async Task<(bool Ok, string? Seen)> TryConnectAsync(CancellationToken ct)
    {
        await DisposeClientAsync();
        string? seen = null;
        var rejected = false;
        var client = new AsyncFtpClient(Host, profile.User, profile.Password ?? "", profile.Port);
        client.Encoding = Encoding.UTF8; // homebrew servers (PS5 ftpsrv) often don't advertise UTF8 but use it
        client.Config.EncryptionMode = profile.Protocol switch
        {
            Protocol.FtpsExplicit => FtpEncryptionMode.Explicit,
            Protocol.FtpsImplicit => FtpEncryptionMode.Implicit,
            _ => FtpEncryptionMode.None,
        };
        client.Config.DataConnectionType = FtpDataConnectionType.AutoPassive;
        client.Config.SocketKeepAlive = true;
        client.Config.ConnectTimeout = 15000;
        client.Config.ReadTimeout = 30000;
        client.Config.DataConnectionConnectTimeout = 15000;
        client.Config.DataConnectionReadTimeout = 30000;
        client.Config.ValidateAnyCertificate = false;
        client.ValidateCertificate += (_, e) =>
        {
            seen = CertificateProvider.Fingerprint(e.Certificate);
            e.Accept = _pinned != null && string.Equals(seen, _pinned, StringComparison.OrdinalIgnoreCase);
            rejected = !e.Accept;
        };
        try
        {
            await client.Connect(ct);
        }
        catch (Exception e) when (rejected && e is AuthenticationException or FtpException or IOException)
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

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct)
    {
        var items = await Guarded(Host, () => Client.GetListing(path, ct));
        var list = items.Where(i => i.Name is not ("." or "..")).Select(ToEntry).ToList();
        // FluentFTP reads "550" on a listing as "no files", so a missing folder looks empty: check it exists.
        if (list.Count == 0 && !await Guarded(Host, () => Client.DirectoryExists(path, ct)))
            throw new DirectoryNotFoundException($"Folder not found: {path}");
        return list;
    }

    public async Task<RemoteEntry?> StatAsync(string path, CancellationToken ct)
    {
        var normalized = "/" + path.Trim('/');
        if (normalized == "/") return new RemoteEntry("/", "/", true, 0, null);
        var parent = normalized[..normalized.LastIndexOf('/')];
        var name = normalized[(normalized.LastIndexOf('/') + 1)..];
        IReadOnlyList<RemoteEntry> siblings;
        try { siblings = await ListAsync(parent.Length == 0 ? "/" : parent, ct); }
        catch (Exception e) when (e is FtpCommandException or DirectoryNotFoundException) { return null; } // parent missing
        return siblings.FirstOrDefault(e => e.Name == name);
    }

    /// <summary>
    /// FluentFTP sometimes fails with NullReferenceException when the server vanished mid-command; callers expect
    /// IOException for a lost connection, so every remote call goes through here.
    /// </summary>
    internal static async Task<T> Guarded<T>(string host, Func<Task<T>> call)
    {
        try { return await call(); }
        catch (NullReferenceException e) { throw new IOException($"Connection to {host} was lost.", e); }
    }

    private Task Guarded(Func<Task> call) => Guarded(Host, async () => { await call(); return true; });

    public async Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) =>
        new ReplyAwaitingStream(this, ct, await Guarded(Host, () => Client.OpenRead(path, FtpDataType.Binary, offset, true, ct)), Client);

    public async Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct)
    {
        if (offset == 0) return new ReplyAwaitingStream(this, ct, await Guarded(Host, () => Client.OpenWrite(path, FtpDataType.Binary, true, ct)), Client);
        // -1 = server has no SIZE command (homebrew servers): trust the offset, which came from the listing.
        var size = await Guarded(Host, () => Client.GetFileSize(path, -1, ct));
        if (size >= 0 && size != offset)
            throw new IOException($"Cannot resume {path}: remote has {size} bytes, expected {offset}.");
        try
        {
            return new ReplyAwaitingStream(this, ct, await Guarded(Host, () => Client.OpenAppend(path, FtpDataType.Binary, false, ct)), Client);
        }
        catch (FtpCommandException e) when (e.CompletionCode is "500" or "502" or "504")
        {
            throw new ResumeNotSupportedException(path); // no APPE: the queue restarts from 0
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct) => Guarded(() => Client.CreateDirectory(path, true, ct));

    public Task RenameAsync(string from, string to, CancellationToken ct) => Guarded(() => Client.Rename(from, to, ct));

    public Task DeleteFileAsync(string path, CancellationToken ct) => Guarded(() => Client.DeleteFile(path, ct));

    public async Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct)
    {
        if (recursive) { await Guarded(() => Client.DeleteDirectory(path, ct)); return; }
        var reply = await Guarded(Host, () => Client.Execute("RMD " + path, ct));
        if (!reply.Success) throw new IOException($"Cannot remove {path}: {reply.Message}");
    }

    public async ValueTask DisposeAsync() => await DisposeClientAsync();

    /// <summary>A transfer was aborted: the control connection is out of step, so close it without QUIT.</summary>
    private volatile bool _broken;

    private async Task DisposeClientAsync()
    {
        if (_client == null) return;
        if (_broken) _client.Config.DisconnectWithQuit = false;
        try { if (_client.IsConnected && !_broken) await _client.Disconnect(); } catch { /* best effort */ }
        _client.Dispose();
        _client = null;
    }

    private static RemoteEntry ToEntry(FtpListItem i) => new(
        i.Name,
        i.FullName,
        i.Type == FtpObjectType.Directory || i.LinkObject?.Type == FtpObjectType.Directory,
        i.Type == FtpObjectType.Directory ? 0 : Math.Max(0, i.Size),
        i.Modified == DateTime.MinValue ? null : new DateTimeOffset(DateTime.SpecifyKind(i.Modified, DateTimeKind.Utc)));

    /// <summary>
    /// FluentFTP needs GetReply() after a data stream closes; this waits for the server's 226 on dispose,
    /// so the transfer is really finished (and errors are surfaced) when the caller's using block ends.
    /// </summary>
    private sealed class ReplyAwaitingStream : Stream
    {
        private readonly FtpRemote owner;
        private readonly Stream inner;
        private readonly AsyncFtpClient client;
        private readonly CancellationTokenRegistration _lifetime;

        /// <param name="ct">The transfer's token: cancelling it at any point (writing, or waiting for the final reply)
        /// aborts the transfer.</param>
        public ReplyAwaitingStream(FtpRemote owner, CancellationToken ct, Stream inner, AsyncFtpClient client)
        {
            this.owner = owner;
            this.inner = inner;
            this.client = client;
            _lifetime = OnCancel(ct);
        }

        private bool _disposed;
        private volatile bool _aborted;

        /// <summary>A cancelled transfer: close the data connection now (a stalled server may never read the rest or
        /// answer), and tell the owner its control connection is no longer in step.</summary>
        private void Abort()
        {
            if (_aborted) return;
            _aborted = true;
            owner._broken = true;
            try { inner.Dispose(); } catch (Exception) { /* already broken */ }
            // The final reply may never come from a stalled server: closing the control connection ends that wait.
            try { client.Config.DisconnectWithQuit = false; client.Dispose(); } catch (Exception) { /* already broken */ }
        }

        private CancellationTokenRegistration OnCancel(CancellationToken ct) =>
            ct.CanBeCanceled ? ct.UnsafeRegister(static s => ((ReplyAwaitingStream)s!).Abort(), this) : default;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await using var _ = OnCancel(ct);
            return await inner.ReadAsync(buffer, ct);
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            await using var _ = OnCancel(ct);
            await inner.WriteAsync(buffer, ct);
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeAsync().AsTask().GetAwaiter().GetResult();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_aborted) return; // closed by Abort; no reply will come in step
                await inner.DisposeAsync();
                FtpReply reply;
                try { reply = await client.GetReply(CancellationToken.None); }
                catch (Exception) when (_aborted) { throw new OperationCanceledException("Transfer aborted."); }
                if (!reply.Success) throw new IOException($"Transfer failed: {reply.Code} {reply.Message}");
            }
            finally
            {
                await _lifetime.DisposeAsync();
            }
        }
    }
}
