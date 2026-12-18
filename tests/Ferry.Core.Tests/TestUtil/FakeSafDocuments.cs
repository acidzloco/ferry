using System.Security;
using Ferry.Core.Storage;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>An in-memory document provider with switches for the provider behaviours phones really have.</summary>
public sealed class FakeSafDocuments : ISafDocuments
{
    public const string Tree = "content://fake/tree/1";

    private sealed class Node
    {
        public required string Id;
        public required string Name;
        public required string? Parent;
        public bool Folder;
        public bool Hidden;
        public byte[] Data = [];
        public DateTime Modified = DateTime.UtcNow;
    }

    private readonly Dictionary<string, Node> _nodes = [];
    private readonly Lock _gate = new();
    private int _next;

    /// <summary>Create with a name that exists → "name (1).ext" (as many providers do).</summary>
    public bool Dedupe { get; set; }
    public bool NoReadWrite { get; set; }
    public bool NoMove { get; set; }
    /// <summary>Read streams can't seek.</summary>
    public bool NoSeek { get; set; }
    /// <summary>The user took the folder's permission away (or the SD card went).</summary>
    public bool Revoked { get; set; }
    /// <summary>Names match ignoring case (shared storage on FUSE, FAT SD cards).</summary>
    public bool CaseInsensitive { get; set; }
    /// <summary>"wt" is refused (some cloud providers).</summary>
    public bool NoTruncate { get; set; }
    /// <summary>The SD card was taken out: every query fails as "not found".</summary>
    public bool Unmounted { get; set; }
    public int ChildrenCalls;

    public FakeSafDocuments() => _nodes["root"] = new Node { Id = "root", Name = "Download", Parent = null, Folder = true };

    private void Check(string treeUri)
    {
        if (Revoked) throw new SecurityException("Permission Denial: no grant for " + treeUri);
        if (Unmounted) throw new FileNotFoundException("No such file.");
        if (treeUri != Tree) throw new FileNotFoundException(treeUri);
    }

    private Node Get(string id) => _nodes.TryGetValue(id, out var n) ? n : throw new FileNotFoundException(id);
    private SafDoc Doc(Node n) => new(n.Id, n.Name, n.Folder, n.Data.Length, n.Modified,
        SafFlags.Write | SafFlags.Delete | SafFlags.Rename | (NoMove ? 0 : SafFlags.Move) | (NoReadWrite ? 0 : SafFlags.ReadWrite));

    public SafDoc Root(string treeUri) { lock (_gate) { Check(treeUri); return Doc(_nodes["root"]); } }

    public IReadOnlyList<SafDoc> Children(string treeUri, string folderId)
    {
        lock (_gate)
        {
            Check(treeUri);
            ChildrenCalls++;
            if (!Get(folderId).Folder) throw new FileNotFoundException(folderId);
            return _nodes.Values.Where(n => n.Parent == folderId && !n.Hidden).Select(Doc).ToList();
        }
    }

    public SafDoc Create(string treeUri, string parentId, string name, bool folder)
    {
        lock (_gate)
        {
            Check(treeUri);
            Get(parentId);
            var final = name;
            if (_nodes.Values.Any(n => n.Parent == parentId && Same(n.Name, name)))
            {
                if (!Dedupe) throw new IOException($"{name} exists");
                final = Deduped(name);
            }
            var node = new Node { Id = "d" + ++_next, Name = final, Parent = parentId, Folder = folder };
            _nodes[node.Id] = node;
            return Doc(node);
        }
    }

    public Stream Open(string treeUri, string docId, SafOpen mode)
    {
        lock (_gate)
        {
            Check(treeUri);
            var n = Get(docId);
            if (n.Folder) throw new FileNotFoundException(docId);
            switch (mode)
            {
                case SafOpen.Read:
                    var copy = new MemoryStream(n.Data, false);
                    return NoSeek ? new ForwardOnly(copy) : copy;
                case SafOpen.ReadWrite when NoReadWrite:
                    throw new NotSupportedException("rw");
                case SafOpen.Truncate when NoTruncate:
                    throw new NotSupportedException("wt");
                case SafOpen.Truncate: n.Data = []; break;
            }
            var s = new NodeStream(this, n);
            if (mode == SafOpen.Append) s.Position = s.Length;
            return s;
        }
    }

    private bool Same(string a, string b) => string.Equals(a, b, CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string Deduped(string name) => $"{Path.GetFileNameWithoutExtension(name)} (1){Path.GetExtension(name)}";

    public SafDoc Rename(string treeUri, string docId, string newName)
    {
        lock (_gate)
        {
            Check(treeUri);
            var n = Get(docId);
            if (_nodes.Values.Any(o => o != n && o.Parent == n.Parent && Same(o.Name, newName)))
            {
                if (!Dedupe) throw new IOException($"{newName} exists");
                newName = Deduped(newName);
            }
            n.Name = newName;
            return Doc(n);
        }
    }

    public void Delete(string treeUri, string docId)
    {
        lock (_gate)
        {
            Check(treeUri);
            Get(docId);
            var gone = new Stack<string>([docId]);
            while (gone.TryPop(out var id))
            {
                foreach (var c in _nodes.Values.Where(x => x.Parent == id).ToList()) gone.Push(c.Id);
                _nodes.Remove(id);
            }
        }
    }

    public string? Move(string treeUri, string docId, string fromParentId, string toParentId)
    {
        lock (_gate)
        {
            Check(treeUri);
            if (NoMove) return null;
            var n = Get(docId);
            Get(toParentId);
            n.Parent = toParentId;
            return n.Id;
        }
    }

    /// <summary>Test helpers: the path a node is at ("a/b.txt"), and removal behind the app's back.</summary>
    public string? Find(string relative)
    {
        lock (_gate)
        {
            var id = "root";
            foreach (var seg in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = _nodes.Values.FirstOrDefault(n => n.Parent == id && n.Name == seg);
                if (next == null) return null;
                id = next.Id;
            }
            return id;
        }
    }

    public byte[] Bytes(string relative) { lock (_gate) return Get(Find(relative)!).Data.ToArray(); }
    public IReadOnlyList<string> Names(string relativeFolder = "")
    {
        lock (_gate) { var id = Find(relativeFolder)!; return _nodes.Values.Where(n => n.Parent == id && !n.Hidden).Select(n => n.Name).Order().ToList(); }
    }
    public void RemoveBehindOurBack(string relative) => Delete(Tree, Find(relative)!);
    /// <summary>A file the provider doesn't list but still counts for name clashes (pending/trashed media items).</summary>
    public void AddHidden(string name)
    {
        lock (_gate) { var n = new Node { Id = "d" + ++_next, Name = name, Parent = "root", Hidden = true }; _nodes[n.Id] = n; }
    }

    private sealed class NodeStream : MemoryStream
    {
        private readonly FakeSafDocuments _owner;
        private readonly Node _node;

        public NodeStream(FakeSafDocuments owner, Node node)
        {
            (_owner, _node) = (owner, node);
            base.Write(node.Data);
            Position = 0;
        }

        public override void Flush() { lock (_owner._gate) { _node.Data = ToArray(); _node.Modified = DateTime.UtcNow; } }
        protected override void Dispose(bool disposing) { if (disposing) Flush(); base.Dispose(disposing); }
    }

    private sealed class ForwardOnly(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
