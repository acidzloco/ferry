using System.Collections.Concurrent;
using Ferry.Core.Remote;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>Shared in-memory "server" so several MemoryRemote connections see the same files.</summary>
public sealed class MemoryServer
{
    public ConcurrentDictionary<string, byte[]> Files { get; } = new();
    public ConcurrentDictionary<string, bool> Dirs { get; } = new(new Dictionary<string, bool> { ["/"] = true });
    /// <summary>Pretend sizes for huge files that are never read fully.</summary>
    public ConcurrentDictionary<string, long> FakeSizes { get; } = new();
    public ConcurrentQueue<long> ReadOffsets { get; } = new();
    public int FailReadAfterBytesOnce { get; set; } = -1;
    public int FailEveryRead { get; set; }
    /// <summary>Next upload stream throws after this many bytes (bytes written so far are kept, like a real server).</summary>
    public int FailWriteAfterBytesOnce { get; set; } = -1;
    /// <summary>Next OpenWriteAsync throws before anything is written.</summary>
    public bool FailOpenWriteOnce { get; set; }
    /// <summary>Server cannot append (like an FTP server without APPE).</summary>
    public bool AppendUnsupported { get; set; }
    /// <summary>Changes what an upload stores (simulates corruption on the server); null = store as sent.</summary>
    public Func<byte[], byte[]>? OnCommit { get; set; }
    public int OpenWriteCalls;
    public TimeSpan ChunkDelay { get; set; }
    public SemaphoreSlim? Gate { get; set; }

    public IRemoteFileSystem Connect() => new MemoryRemote(this);
}

public sealed class MemoryRemote(MemoryServer s) : IRemoteFileSystem
{
    public bool IsConnected { get; private set; }
    public string? Fingerprint => null;

    public Task ConnectAsync(CancellationToken ct) { IsConnected = true; return Task.CompletedTask; }

    private static string Norm(string p) => "/" + p.Replace('\\', '/').Trim('/');
    private static string Parent(string p) { var n = Norm(p); var i = n.LastIndexOf('/'); return i <= 0 ? "/" : n[..i]; }

    public Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct)
    {
        var dir = Norm(path);
        var list = new List<RemoteEntry>();
        foreach (var d in s.Dirs.Keys.Where(d => d != "/" && Parent(d) == dir))
            list.Add(new RemoteEntry(d[(d.LastIndexOf('/') + 1)..], d, true, 0, null));
        foreach (var (f, data) in s.Files.Where(kv => Parent(kv.Key) == dir))
            list.Add(new RemoteEntry(f[(f.LastIndexOf('/') + 1)..], f, false, s.FakeSizes.GetValueOrDefault(f, data.Length), null));
        return Task.FromResult<IReadOnlyList<RemoteEntry>>(list);
    }

    public Task<RemoteEntry?> StatAsync(string path, CancellationToken ct)
    {
        var p = Norm(path);
        if (s.Dirs.ContainsKey(p)) return Task.FromResult<RemoteEntry?>(new RemoteEntry(p[(p.LastIndexOf('/') + 1)..], p, true, 0, null));
        return Task.FromResult(s.Files.TryGetValue(p, out var d)
            ? new RemoteEntry(p[(p.LastIndexOf('/') + 1)..], p, false, s.FakeSizes.GetValueOrDefault(p, d.Length), null)
            : null);
    }

    public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct)
    {
        s.ReadOffsets.Enqueue(offset);
        if (s.FailEveryRead > 0) { s.FailEveryRead--; throw new IOException("server unreachable"); }
        var data = s.Files[Norm(path)];
        Stream st = new MemoryStream(data, (int)Math.Min(offset, data.Length), data.Length - (int)Math.Min(offset, data.Length), false);
        if (s.FailReadAfterBytesOnce >= 0)
        {
            var after = s.FailReadAfterBytesOnce;
            s.FailReadAfterBytesOnce = -1;
            st = new FlakyStream(st, after);
        }
        return Task.FromResult<Stream>(new SlowStream(st, s.ChunkDelay, s.Gate));
    }

    public Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct)
    {
        Interlocked.Increment(ref s.OpenWriteCalls);
        if (s.FailOpenWriteOnce) { s.FailOpenWriteOnce = false; throw new IOException("server busy"); }
        if (offset > 0 && s.AppendUnsupported) throw new ResumeNotSupportedException(path);
        var p = Norm(path);
        var existing = s.Files.GetValueOrDefault(p) ?? [];
        var ms = new CommitStream(bytes => s.Files[p] = s.OnCommit?.Invoke(bytes) ?? bytes, s.FailWriteAfterBytesOnce);
        s.FailWriteAfterBytesOnce = -1;
        ms.Write(existing, 0, (int)Math.Min(offset, existing.Length));
        ms.Armed = true;
        return Task.FromResult<Stream>(ms);
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        var p = Norm(path);
        while (p != "/") { s.Dirs[p] = true; p = Parent(p); }
        return Task.CompletedTask;
    }

    public Task RenameAsync(string from, string to, CancellationToken ct)
    {
        s.Files.TryRemove(Norm(from), out var d);
        s.Files[Norm(to)] = d!;
        return Task.CompletedTask;
    }

    public Task DeleteFileAsync(string path, CancellationToken ct) { s.Files.TryRemove(Norm(path), out _); return Task.CompletedTask; }
    public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct) { s.Dirs.TryRemove(Norm(path), out _); return Task.CompletedTask; }
    public ValueTask DisposeAsync() { IsConnected = false; return ValueTask.CompletedTask; }

    private sealed class CommitStream(Action<byte[]> commit, int failAfter) : MemoryStream
    {
        private long _written;
        public bool Armed;
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Armed && failAfter >= 0 && _written + count > failAfter)
            {
                var keep = (int)(failAfter - _written);
                base.Write(buffer, offset, keep);
                _written = failAfter;
                throw new IOException("Connection reset during upload (simulated)");
            }
            base.Write(buffer, offset, count);
            if (Armed) _written += count;
        }
        public override void Write(ReadOnlySpan<byte> buffer) { var a = buffer.ToArray(); Write(a, 0, a.Length); }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { Write(buffer.Span); return ValueTask.CompletedTask; }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) { Write(buffer, offset, count); return Task.CompletedTask; }
        protected override void Dispose(bool disposing) { if (disposing) commit(ToArray()); base.Dispose(disposing); }
    }

    private sealed class SlowStream(Stream inner, TimeSpan delay, SemaphoreSlim? gate) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => inner.Length; public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (gate != null) { await gate.WaitAsync(ct); gate.Release(); }
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            return await inner.ReadAsync(buffer[..Math.Min(buffer.Length, 64 * 1024)], ct);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
