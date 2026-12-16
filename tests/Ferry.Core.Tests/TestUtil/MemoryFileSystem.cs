using Ferry.Core.Storage;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>In-memory IFileSystem with Windows-style paths: proves server and queue never go around the seam.</summary>
public sealed class MemoryFileSystem : IFileSystem
{
    private sealed class Node
    {
        public bool IsFolder;
        public MemoryStream? Data;
        public DateTime Modified = DateTime.UtcNow;
    }

    private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public MemoryFileSystem(params string[] roots)
    {
        foreach (var r in roots) CreateFolder(r);
    }

    private static string Key(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length > 3 ? full.TrimEnd('\\') : full; // "M:\" stays as is
    }

    public FsEntry? Stat(string path)
    {
        lock (_gate)
        {
            var k = Key(path);
            return _nodes.TryGetValue(k, out var n) ? Entry(k, n) : null;
        }
    }

    private static FsEntry Entry(string k, Node n) =>
        new(Path.GetFileName(k), k, n.IsFolder, n.IsFolder ? 0 : n.Data!.Length, n.Modified, false);

    public IReadOnlyList<FsEntry> List(string folder)
    {
        lock (_gate)
        {
            var k = Key(folder);
            if (!_nodes.TryGetValue(k, out var n) || !n.IsFolder) throw new DirectoryNotFoundException($"Folder not found: {folder}");
            return _nodes.Where(e => string.Equals(Path.GetDirectoryName(e.Key), k, StringComparison.OrdinalIgnoreCase) && e.Key != k)
                .Select(e => Entry(e.Key, e.Value)).ToList();
        }
    }

    public void CreateFolder(string path)
    {
        lock (_gate)
        {
            for (var k = Key(path); k != null; k = Path.GetDirectoryName(k))
            {
                if (_nodes.TryGetValue(k, out var n))
                {
                    if (!n.IsFolder) throw new IOException($"A file is in the way: {k}");
                    continue;
                }
                _nodes[k] = new Node { IsFolder = true };
            }
        }
    }

    public Stream OpenRead(string path, long offset = 0)
    {
        lock (_gate)
        {
            if (!_nodes.TryGetValue(Key(path), out var n) || n.IsFolder) throw new FileNotFoundException("Not found", path);
            var copy = new MemoryStream(n.Data!.ToArray(), writable: false);
            copy.Position = Math.Min(offset, copy.Length);
            return copy;
        }
    }

    public Stream OpenWrite(string path, FsWriteMode mode)
    {
        lock (_gate)
        {
            var n = FileNode(path, mustNotExist: mode == FsWriteMode.CreateNew);
            if (mode == FsWriteMode.Truncate) n.Data!.SetLength(0);
            return new NodeStream(this, n, mode == FsWriteMode.Append ? n.Data!.Length : 0);
        }
    }

    public Stream OpenWriteAt(string path, long offset)
    {
        lock (_gate)
        {
            var n = FileNode(path, mustNotExist: false);
            n.Data!.SetLength(offset);
            return new NodeStream(this, n, offset);
        }
    }

    private Node FileNode(string path, bool mustNotExist)
    {
        var k = Key(path);
        if (_nodes.TryGetValue(k, out var n))
        {
            if (n.IsFolder) throw new UnauthorizedAccessException($"Is a folder: {path}");
            if (mustNotExist) throw new IOException($"Already exists: {path}");
            return n;
        }
        var parent = Path.GetDirectoryName(k);
        if (parent == null || !_nodes.TryGetValue(parent, out var p) || !p.IsFolder) throw new DirectoryNotFoundException($"Folder not found: {parent}");
        return _nodes[k] = new Node { Data = new MemoryStream() };
    }

    public void SetLength(string path, long length)
    {
        lock (_gate)
        {
            if (!_nodes.TryGetValue(Key(path), out var n) || n.IsFolder) throw new FileNotFoundException("Not found", path);
            n.Data!.SetLength(length);
        }
    }

    public void DeleteFile(string path)
    {
        lock (_gate)
        {
            var k = Key(path);
            if (_nodes.TryGetValue(k, out var n) && !n.IsFolder) _nodes.Remove(k);
        }
    }

    public void DeleteFolder(string path, bool recursive)
    {
        lock (_gate)
        {
            var k = Key(path);
            if (!_nodes.TryGetValue(k, out var n) || !n.IsFolder) throw new DirectoryNotFoundException(path);
            var inside = _nodes.Keys.Where(x => x.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
            if (inside.Count > 0 && !recursive) throw new IOException($"Folder not empty: {path}");
            foreach (var x in inside) _nodes.Remove(x);
            _nodes.Remove(k);
        }
    }

    public void Move(string from, string to, bool overwrite)
    {
        lock (_gate)
        {
            var f = Key(from);
            var t = Key(to);
            if (!_nodes.TryGetValue(f, out var n)) throw new FileNotFoundException("Not found", from);
            if (_nodes.TryGetValue(t, out var existing))
            {
                if (!overwrite || existing.IsFolder || n.IsFolder) throw new IOException($"Already exists: {to}");
                _nodes.Remove(t);
            }
            var parent = Path.GetDirectoryName(t);
            if (parent == null || !_nodes.ContainsKey(parent)) throw new DirectoryNotFoundException(parent);
            foreach (var x in _nodes.Keys.Where(x => x.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _nodes[t + x[f.Length..]] = _nodes[x];
                _nodes.Remove(x);
            }
            _nodes.Remove(f);
            _nodes[t] = n;
        }
    }

    public string? ResolveLink(string path) => null;
    public string Combine(string folder, string name) => Path.Combine(folder, name);
    public string? Parent(string path) => Path.GetDirectoryName(path);
    public string FileName(string path) => Path.GetFileName(path);

    /// <summary>Writes straight into the node's bytes (under the file system's lock).</summary>
    private sealed class NodeStream(MemoryFileSystem fs, Node node, long position) : Stream
    {
        private long _pos = position;
        public override bool CanRead => false;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Length { get { lock (fs._gate) return node.Data!.Length; } }
        public override long Position { get => _pos; set => _pos = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => _pos = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _pos + offset,
            _ => Length + offset,
        };
        public override void SetLength(long value) { lock (fs._gate) node.Data!.SetLength(value); }
        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (fs._gate)
            {
                node.Data!.Position = _pos;
                node.Data.Write(buffer, offset, count);
                node.Modified = DateTime.UtcNow;
            }
            _pos += count;
        }
    }
}
