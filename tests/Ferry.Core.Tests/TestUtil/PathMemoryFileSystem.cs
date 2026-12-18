using Ferry.Core.Storage;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>In-memory IFileSystem whose paths are plain strings joined with '/' (phone-style: "saf:k1/a", "/storage/x"),
/// with no normalising — so a test sees exactly the path a caller handed down.</summary>
public sealed class PathMemoryFileSystem : IFileSystem
{
    private readonly Dictionary<string, MemoryStream?> _nodes = new(StringComparer.Ordinal); // null = folder
    private readonly Lock _gate = new();

    public PathMemoryFileSystem(params string[] folders) { foreach (var f in folders) _nodes[f] = null; }

    public IReadOnlyCollection<string> Paths { get { lock (_gate) return _nodes.Keys.ToList(); } }

    public byte[] Bytes(string path) { lock (_gate) return _nodes[path]!.ToArray(); }

    public FsEntry? Stat(string path)
    {
        lock (_gate)
            return _nodes.TryGetValue(path, out var n) ? new FsEntry(FileName(path), path, n == null, n?.Length ?? 0, DateTime.UtcNow, false) : null;
    }

    public IReadOnlyList<FsEntry> List(string folder)
    {
        lock (_gate)
        {
            if (!_nodes.TryGetValue(folder, out var f) || f != null) throw new DirectoryNotFoundException(folder);
            return _nodes.Keys.Where(k => Parent(k) == folder).Select(k => Stat(k)!).ToList();
        }
    }

    public void CreateFolder(string path) { lock (_gate) _nodes.TryAdd(path, null); }

    /// <summary>Optional: wraps every stream OpenRead returns (e.g. one that blocks, to hold a transfer running).</summary>
    public Func<Stream, Stream>? WrapRead { get; set; }

    public Stream OpenRead(string path, long offset = 0)
    {
        lock (_gate)
        {
            if (!_nodes.TryGetValue(path, out var n) || n == null) throw new FileNotFoundException(path);
            var s = new MemoryStream(n.ToArray()) { Position = offset };
            return WrapRead?.Invoke(s) ?? s;
        }
    }

    public Stream OpenWrite(string path, FsWriteMode mode)
    {
        lock (_gate)
        {
            var exists = _nodes.TryGetValue(path, out var n) && n != null;
            if (mode == FsWriteMode.CreateNew && exists) throw new IOException($"{path} exists");
            if (!exists || mode == FsWriteMode.Truncate) _nodes[path] = n = new MemoryStream();
            return new Writer(this, path, mode == FsWriteMode.Append ? n!.ToArray() : []);
        }
    }

    public Stream OpenWriteAt(string path, long offset)
    {
        lock (_gate)
        {
            var old = _nodes.TryGetValue(path, out var n) && n != null ? n.ToArray() : [];
            _nodes[path] = new MemoryStream();
            return new Writer(this, path, old.Take((int)Math.Min(offset, old.Length)).ToArray());
        }
    }

    public void SetLength(string path, long length) { lock (_gate) _nodes[path]!.SetLength(length); }
    public void DeleteFile(string path) { lock (_gate) _nodes.Remove(path); }
    public void DeleteFolder(string path, bool recursive)
    {
        lock (_gate) foreach (var k in _nodes.Keys.Where(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal)).ToList()) _nodes.Remove(k);
    }

    public void Move(string from, string to, bool overwrite)
    {
        lock (_gate)
        {
            if (!overwrite && _nodes.ContainsKey(to)) throw new IOException($"{to} exists");
            _nodes[to] = _nodes[from];
            _nodes.Remove(from);
        }
    }

    public string? ResolveLink(string path) => null;
    public string Combine(string folder, string name) => folder + "/" + name;
    public string? Parent(string path) { var i = path.LastIndexOf('/'); return i <= 0 ? null : path[..i]; }
    public string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private sealed class Writer : MemoryStream
    {
        private readonly PathMemoryFileSystem _fs;
        private readonly string _path;
        private bool _saved;

        public Writer(PathMemoryFileSystem fs, string path, byte[] start)
        {
            (_fs, _path) = (fs, path);
            Write(start);
        }

        protected override void Dispose(bool disposing)
        {
            if (!_saved) { _saved = true; lock (_fs._gate) _fs._nodes[_path] = new MemoryStream(ToArray()); }
            base.Dispose(disposing);
        }
    }
}
