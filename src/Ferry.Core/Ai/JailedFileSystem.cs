using Ferry.Core.Server;
using Ferry.Core.Storage;

namespace Ferry.Core.Ai;

/// <summary>
/// The local disk as an AI may touch it: only inside the owner's current AI folders, checked again on every call (so a
/// folder removed or made read-only in Settings applies at once, and a subfolder swapped for a junction after an
/// approval is refused when the file opens). A path is accepted when its part below the folder keeps the AI path rules,
/// no existing step is a link/junction or a Hidden+System item, and its final real path is still inside the folder's
/// real path. Links are never followed and never listed. Refusals are <see cref="UnauthorizedAccessException"/> with
/// <see cref="AiText.OutsideReach"/> or <see cref="AiText.ReadOnly"/>. (A local process racing a swap between this check
/// and the open is the accepted check-then-open risk in AUDIT.md.)
/// </summary>
public sealed class JailedFileSystem(Func<IReadOnlyList<AiFolder>> folders, IFileSystem? inner = null) : IFileSystem
{
    private readonly IFileSystem _fs = inner ?? LocalDiskFileSystem.Instance;
    private static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The physical path of <paramref name="segments"/> (already-checked AI path segments) in <paramref name="folder"/>.</summary>
    public string ToPhysical(AiFolder folder, IReadOnlyList<string> segments)
    {
        var p = Path.Combine([Path.GetFullPath(folder.Path), .. segments]);
        Check(p, write: false);
        return p;
    }

    /// <summary>Throws (UnauthorizedAccessException) unless <paramref name="path"/> may be written: inside a folder that
    /// isn't read-only, not the folder itself, no link on the way.</summary>
    public void CheckWrite(string path) => Check(path, write: true, rootAllowed: false);

    /// <summary>The AI folder holding <paramref name="path"/> (after the full check).</summary>
    public AiFolder FolderOf(string path) => Check(path, write: false);

    private AiFolder Check(string path, bool write, bool rootAllowed = true)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { throw Outside(); }
        foreach (var f in folders())
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.Path));
            var isRoot = string.Equals(full, root, Cmp);
            if (!isRoot && !full.StartsWith(root + Path.DirectorySeparatorChar, Cmp)) continue;
            if (write && f.ReadOnly) throw new UnauthorizedAccessException(AiText.ReadOnly);
            if (isRoot && !rootAllowed) throw Outside();
            var rel = isRoot ? "" : full[(root.Length + 1)..];
            try { AiPaths.Segments(rel.Replace(Path.DirectorySeparatorChar, '/'), local: true); }
            catch (AiRefusedException) { throw Outside(); }
            var current = root;
            foreach (var seg in rel.Length == 0 ? [] : rel.Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, seg);
                if (_fs.Stat(current) is not { } e) break; // nothing further exists, so nothing further is a link
                if (e.IsProtected || e.IsLink) throw Outside();
            }
            var realRoot = ShareRoot.RealPath(root);
            var real = ShareRoot.RealPath(full);
            if (!string.Equals(real, realRoot, Cmp) && !real.StartsWith(realRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, Cmp))
                throw Outside();
            return f;
        }
        throw Outside();
    }

    private static UnauthorizedAccessException Outside() => new(AiText.OutsideReach);

    public FsEntry? Stat(string path) { Check(path, false); return _fs.Stat(path); }

    public IReadOnlyList<FsEntry> List(string folder) => [.. ListAll(folder).Where(e => !e.IsLink && !e.IsProtected)];

    /// <summary>Every entry, links and protected items included (for counting what a walk leaves out).</summary>
    internal IReadOnlyList<FsEntry> ListAll(string folder) { Check(folder, false); return _fs.List(folder); }

    // The root itself is allowed: it exists already, so this changes nothing (a download makes sure its folder exists).
    public void CreateFolder(string path) { Check(path, true, rootAllowed: true); _fs.CreateFolder(path); }
    public Stream OpenRead(string path, long offset = 0) { Check(path, false, rootAllowed: false); return _fs.OpenRead(path, offset); }
    public Stream OpenWrite(string path, FsWriteMode mode) { Check(path, true, rootAllowed: false); return _fs.OpenWrite(path, mode); }
    public Stream OpenWriteAt(string path, long offset) { Check(path, true, rootAllowed: false); return _fs.OpenWriteAt(path, offset); }
    public void SetLength(string path, long length) { Check(path, true, rootAllowed: false); _fs.SetLength(path, length); }
    public void DeleteFile(string path) { Check(path, true, rootAllowed: false); _fs.DeleteFile(path); }
    public void DeleteFolder(string path, bool recursive) { Check(path, true, rootAllowed: false); _fs.DeleteFolder(path, recursive); }

    public void Move(string from, string to, bool overwrite)
    {
        Check(from, true, rootAllowed: false);
        Check(to, true, rootAllowed: false);
        _fs.Move(from, to, overwrite);
    }

    public string? ResolveLink(string path) { Check(path, false); return null; } // links are never followed here
    public string Combine(string folder, string name) => _fs.Combine(folder, name);
    public string? Parent(string path) => _fs.Parent(path);
    public string FileName(string path) => _fs.FileName(path);
}
