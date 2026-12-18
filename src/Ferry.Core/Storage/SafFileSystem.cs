using System.Security;
using Ferry.Core.Remote;

namespace Ferry.Core.Storage;

/// <summary>
/// One granted Android storage tree as an <see cref="IFileSystem"/>. Paths are "saf:&lt;key&gt;/a/b" (the root path plus '/'
/// segments). Document ids are found by walking children by exact name and cached; a not-found clears the cache and walks
/// once more. A provider that renames a new document to avoid a clash counts as "already exists" (the stray copy is
/// removed). Resume needs "rw" (writes) or a seekable stream (reads); without them <see cref="ResumeNotSupportedException"/>
/// tells the queue to start over from 0. Lost access → UnauthorizedAccessException naming the folder.
/// </summary>
public sealed class SafFileSystem(string rootPath, string treeUri, ISafDocuments docs, string? displayName = null) : IFileSystem
{
    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal); // relative path → document id
    private readonly Lock _gate = new();
    private string Name => displayName ?? rootPath;

    public static string LostText(string folder) => $"Ferry no longer has access to {folder}.";

    // --- path handling -------------------------------------------------------------------------------------------

    private string Relative(string path) =>
        PhonePaths.TryRelative(rootPath, path, out var rel) ? rel : throw new UnauthorizedAccessException(CompositeFileSystem.OutsideText);

    private static string? ParentOf(string rel) => rel.Length == 0 ? null : rel.Contains('/') ? rel[..rel.LastIndexOf('/')] : "";
    private static string LastName(string rel) => rel[(rel.LastIndexOf('/') + 1)..];

    public string Combine(string folder, string name)
    {
        Relative(folder);
        if (!PhonePaths.IsValidName(name)) throw new UnauthorizedAccessException(CompositeFileSystem.OutsideText);
        return folder + "/" + name;
    }

    public string? Parent(string path)
    {
        var rel = Relative(path);
        return rel.Length == 0 ? null : path[..path.LastIndexOf('/')];
    }

    public string FileName(string path)
    {
        var rel = Relative(path);
        return rel.Length == 0 ? Name : LastName(rel);
    }

    public string? ResolveLink(string path) { Relative(path); return null; }

    // --- provider access -----------------------------------------------------------------------------------------

    /// <summary>Runs a provider call: lost access becomes a clear UnauthorizedAccessException; a not-found clears the id
    /// cache and runs the call once more (the tree changed behind our back); a second not-found while the granted folder
    /// itself can't be found any more (SD card out) is lost access too.</summary>
    private T Call<T>(Func<T> op)
    {
        try
        {
            try { return op(); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                ClearCache();
                try { return op(); }
                catch (Exception again) when (again is FileNotFoundException or DirectoryNotFoundException && !RootAlive())
                {
                    throw new UnauthorizedAccessException(LostText(Name), again);
                }
            }
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException(LostText(Name), e);
        }
    }

    private bool RootAlive()
    {
        try { docs.Root(treeUri); return true; }
        catch (Exception) { return false; }
    }

    /// <summary>The child with this name: exact first, else one that differs only in case — on case-insensitive storage
    /// (shared storage, FAT SD cards) that one is the same file, and treating it as existing keeps the provider from
    /// quietly renaming ours to "name (1)".</summary>
    private static SafDoc? Match(IReadOnlyList<SafDoc> children, string name) =>
        children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal))
        ?? children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private void Call(Action op) => Call(() => { op(); return 0; });

    private void ClearCache() { lock (_gate) _ids.Clear(); }

    private void Forget(string rel)
    {
        lock (_gate)
            foreach (var k in _ids.Keys.Where(k => k == rel || k.StartsWith(rel + "/", StringComparison.Ordinal)).ToList()) _ids.Remove(k);
    }

    /// <summary>The document at a relative path, or null. The parent's id comes from the cache when known (only the last
    /// step queries the provider for fresh metadata); a stale cached id throws FileNotFoundException from the provider,
    /// which makes <see cref="Call{T}"/> clear the cache and walk again.</summary>
    private SafDoc? Find(string rel)
    {
        if (rel.Length == 0) return docs.Root(treeUri);
        var parentId = FolderId(ParentOf(rel)!);
        if (parentId == null) return null;
        var name = LastName(rel);
        var child = Match(docs.Children(treeUri, parentId), name);
        if (child == null) { Forget(rel); return null; }
        lock (_gate) _ids[rel] = child.Id;
        return child;
    }

    private string? FolderId(string rel)
    {
        if (rel.Length == 0) return docs.Root(treeUri).Id;
        lock (_gate)
            if (_ids.TryGetValue(rel, out var id)) return id;
        return Find(rel) is { IsFolder: true } d ? d.Id : null;
    }

    private SafDoc Folder(string rel, string path) =>
        Find(rel) is { IsFolder: true } f ? f : throw new DirectoryNotFoundException($"Folder not found: {path}");

    private SafDoc FileDoc(string rel, string path) =>
        Find(rel) is { IsFolder: false } f ? f : throw new FileNotFoundException($"File not found: {path}", path);

    /// <summary>Creates a document and insists the provider used our name; otherwise removes its copy and reports a clash.</summary>
    private SafDoc Create(string parentId, string name, bool folder)
    {
        var d = docs.Create(treeUri, parentId, name, folder);
        if (!string.Equals(d.Name, name, StringComparison.Ordinal))
        {
            try { docs.Delete(treeUri, d.Id); } catch (Exception) { /* best effort: the clash is reported either way */ }
            throw new IOException($"{name} already exists.");
        }
        return d;
    }

    // --- IFileSystem ---------------------------------------------------------------------------------------------

    public FsEntry? Stat(string path)
    {
        var rel = Relative(path);
        return Call(() => Find(rel) is { } d ? Entry(path, rel, d) : null);
    }

    private FsEntry Entry(string path, string rel, SafDoc d) =>
        new(rel.Length == 0 ? Name : d.Name, path, d.IsFolder, d.IsFolder ? 0 : d.Size, d.ModifiedUtc, false);

    public IReadOnlyList<FsEntry> List(string folder)
    {
        var rel = Relative(folder);
        return Call(() =>
        {
            var f = Folder(rel, folder);
            return docs.Children(treeUri, f.Id)
                .Where(c => PhonePaths.IsValidName(c.Name))
                .Select(c => new FsEntry(c.Name, folder + "/" + c.Name, c.IsFolder, c.IsFolder ? 0 : c.Size, c.ModifiedUtc, false))
                .ToList();
        });
    }

    public void CreateFolder(string path)
    {
        var rel = Relative(path);
        if (rel.Length == 0) return;
        Call(() =>
        {
            var doc = docs.Root(treeUri);
            var walked = "";
            foreach (var seg in rel.Split('/'))
            {
                walked = walked.Length == 0 ? seg : walked + "/" + seg;
                var child = Match(docs.Children(treeUri, doc.Id), seg);
                if (child is { IsFolder: false }) throw new IOException($"A file is in the way: {rootPath}/{walked}");
                doc = child ?? Create(doc.Id, seg, folder: true);
                lock (_gate) _ids[walked] = doc.Id;
            }
        });
    }

    public Stream OpenRead(string path, long offset = 0)
    {
        var rel = Relative(path);
        return Call(() =>
        {
            var d = FileDoc(rel, path);
            var s = docs.Open(treeUri, d.Id, SafOpen.Read);
            if (offset <= 0) return s;
            if (!s.CanSeek) { s.Dispose(); throw new ResumeNotSupportedException(path); }
            s.Position = offset;
            return s;
        });
    }

    public Stream OpenWrite(string path, FsWriteMode mode)
    {
        var rel = Relative(path);
        if (rel.Length == 0) throw new UnauthorizedAccessException(CompositeFileSystem.OutsideText);
        return Call(() =>
        {
            var parent = Folder(ParentOf(rel)!, path);
            var name = LastName(rel);
            var existing = Match(docs.Children(treeUri, parent.Id), name);
            if (existing is { IsFolder: true }) throw new IOException($"A folder is in the way: {path}");
            if (existing != null)
                return mode switch
                {
                    FsWriteMode.CreateNew => throw new IOException($"{name} already exists."),
                    FsWriteMode.Append => docs.Open(treeUri, existing.Id, SafOpen.Append),
                    _ => Truncate(existing, parent, name, rel),
                };
            return Fresh(parent, name, rel);
        });
    }

    /// <summary>A new, empty document opened with "w" (the one mode every provider that can create files offers).</summary>
    private Stream Fresh(SafDoc parent, string name, string rel)
    {
        var created = Create(parent.Id, name, folder: false);
        lock (_gate) _ids[rel] = created.Id;
        return docs.Open(treeUri, created.Id, SafOpen.Write);
    }

    /// <summary>"wt"; a provider without it (some cloud folders) gets the old document deleted and a fresh one.</summary>
    private Stream Truncate(SafDoc existing, SafDoc parent, string name, string rel)
    {
        try { return docs.Open(treeUri, existing.Id, SafOpen.Truncate); }
        catch (NotSupportedException)
        {
            docs.Delete(treeUri, existing.Id);
            Forget(rel);
            return Fresh(parent, name, rel);
        }
    }

    public Stream OpenWriteAt(string path, long offset)
    {
        if (offset <= 0) return OpenWrite(path, FsWriteMode.Truncate);
        var rel = Relative(path);
        return Call(() =>
        {
            var d = Find(rel);
            if (d == null) { using (OpenWrite(path, FsWriteMode.CreateNew)) { } d = FileDoc(rel, path); }
            if (d.IsFolder) throw new IOException($"A folder is in the way: {path}");
            Stream s;
            try { s = docs.Open(treeUri, d.Id, SafOpen.ReadWrite); }
            catch (NotSupportedException) { throw new ResumeNotSupportedException(path); }
            if (!s.CanSeek) { s.Dispose(); throw new ResumeNotSupportedException(path); }
            s.SetLength(offset);
            s.Position = offset;
            return s;
        });
    }

    public void SetLength(string path, long length)
    {
        var rel = Relative(path);
        Call(() =>
        {
            var d = FileDoc(rel, path);
            Stream s;
            try { s = docs.Open(treeUri, d.Id, SafOpen.ReadWrite); }
            catch (NotSupportedException) { throw new IOException($"Can't change the size of {path} in this folder."); }
            using (s) s.SetLength(length);
        });
    }

    public void DeleteFile(string path)
    {
        var rel = Relative(path);
        Call(() => { docs.Delete(treeUri, FileDoc(rel, path).Id); Forget(rel); });
    }

    public void DeleteFolder(string path, bool recursive)
    {
        var rel = Relative(path);
        if (rel.Length == 0) throw new UnauthorizedAccessException("A granted folder itself can't be deleted here.");
        Call(() =>
        {
            var f = Folder(rel, path);
            if (!recursive && docs.Children(treeUri, f.Id).Count > 0) throw new IOException($"Folder not empty: {path}");
            docs.Delete(treeUri, f.Id);
            Forget(rel);
        });
    }

    public void Move(string from, string to, bool overwrite)
    {
        var a = Relative(from);
        var b = Relative(to);
        if (a.Length == 0 || b.Length == 0) throw new UnauthorizedAccessException(CompositeFileSystem.OutsideText);
        Call(() =>
        {
            var src = Find(a) ?? throw new FileNotFoundException($"Not found: {from}", from);
            var fromParent = Folder(ParentOf(a)!, from);
            var toParent = Folder(ParentOf(b)!, to);
            var newName = LastName(b);
            var target = Match(docs.Children(treeUri, toParent.Id), newName);
            if (target != null && target.Id == src.Id) target = null; // a case-only rename of the file itself
            if (target != null)
            {
                if (!overwrite || target.IsFolder) throw new IOException($"{newName} already exists.");
                docs.Delete(treeUri, target.Id);
            }
            var id = src.Id;
            if (fromParent.Id != toParent.Id)
            {
                if (docs.Move(treeUri, id, fromParent.Id, toParent.Id) is { } moved) id = moved;
                else
                {
                    if (src.IsFolder) throw new IOException($"This folder's app can't move folders: {from}");
                    var copy = Create(toParent.Id, newName, folder: false);
                    using (var r = docs.Open(treeUri, src.Id, SafOpen.Read))
                    using (var w = docs.Open(treeUri, copy.Id, SafOpen.Write))
                        r.CopyTo(w);
                    docs.Delete(treeUri, src.Id);
                    Forget(a);
                    return;
                }
            }
            Forget(a);
            Forget(b);
            if (!string.Equals(LastName(a), newName, StringComparison.Ordinal))
            {
                var renamed = docs.Rename(treeUri, id, newName);
                if (!string.Equals(renamed.Name, newName, StringComparison.Ordinal))
                {
                    // The provider dodged a clash we couldn't see ("name (1).ext"): put the name back and say so.
                    try { docs.Rename(treeUri, renamed.Id, LastName(a)); } catch (Exception) { /* best effort; the clash is reported */ }
                    throw new IOException($"{newName} already exists.");
                }
            }
        });
    }
}
