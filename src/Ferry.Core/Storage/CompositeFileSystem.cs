namespace Ferry.Core.Storage;

/// <summary>One storage root on the phone: a granted SAF tree ("saf:&lt;key&gt;") or a disk folder ("/storage/emulated/0").</summary>
public sealed record FsRoot(string Path, string Name, IFileSystem Backend);

/// <summary>
/// The phone's local files as one <see cref="IFileSystem"/>: routes each path to the root that owns it and refuses anything
/// that isn't inside a root by <see cref="PhonePaths"/> rules ("..", ".", empty segments, '\', ':', control characters,
/// unknown roots) with UnauthorizedAccessException — nothing escapes a granted folder. Backends see paths unchanged.
/// </summary>
public sealed class CompositeFileSystem : IFileSystem
{
    public const string OutsideText = "Outside the granted folders.";

    private readonly IReadOnlyDictionary<string, string> _gone;

    /// <param name="gone">Folders that were granted earlier in this run and are gone now (revoked, forgotten, SD card out),
    /// root path → name: their paths fail with "Ferry no longer has access to &lt;name&gt;." instead of "outside".</param>
    public CompositeFileSystem(IReadOnlyList<FsRoot> roots, IReadOnlyDictionary<string, string>? gone = null)
    {
        _gone = gone ?? new Dictionary<string, string>();
        foreach (var r in roots)
        {
            if (string.IsNullOrEmpty(r.Path) || r.Path.EndsWith('/')) throw new ArgumentException($"Bad root path '{r.Path}'.", nameof(roots));
            if (roots.Any(o => !ReferenceEquals(o, r) && (o.Path == r.Path || PhonePaths.TryRelative(o.Path, r.Path, out _))))
                throw new ArgumentException($"Root '{r.Path}' overlaps another root.", nameof(roots));
        }
        Roots = roots;
    }

    public IReadOnlyList<FsRoot> Roots { get; }

    private FsRoot Owner(string path)
    {
        foreach (var r in Roots)
            if (PhonePaths.TryRelative(r.Path, path, out _)) return r;
        foreach (var (root, name) in _gone)
            if (PhonePaths.TryRelative(root, path, out _)) throw new UnauthorizedAccessException(SafFileSystem.LostText(name));
        throw new UnauthorizedAccessException(OutsideText);
    }

    public FsEntry? Stat(string path) => Owner(path).Backend.Stat(path);
    public IReadOnlyList<FsEntry> List(string folder) => Owner(folder).Backend.List(folder);
    public void CreateFolder(string path) => Owner(path).Backend.CreateFolder(path);
    public Stream OpenRead(string path, long offset = 0) => Owner(path).Backend.OpenRead(path, offset);
    public Stream OpenWrite(string path, FsWriteMode mode) => Owner(path).Backend.OpenWrite(path, mode);
    public Stream OpenWriteAt(string path, long offset) => Owner(path).Backend.OpenWriteAt(path, offset);
    public void SetLength(string path, long length) => Owner(path).Backend.SetLength(path, length);
    public void DeleteFile(string path) => Owner(path).Backend.DeleteFile(path);

    public void DeleteFolder(string path, bool recursive)
    {
        var root = Owner(path);
        if (root.Path == path) throw new UnauthorizedAccessException("A granted folder itself can't be deleted here.");
        root.Backend.DeleteFolder(path, recursive);
    }

    public void Move(string from, string to, bool overwrite)
    {
        var a = Owner(from);
        var b = Owner(to);
        if (!ReferenceEquals(a, b)) throw new IOException("Can't move between different storage folders.");
        a.Backend.Move(from, to, overwrite);
    }

    public string? ResolveLink(string path) => Owner(path).Backend.ResolveLink(path);

    public string Combine(string folder, string name)
    {
        Owner(folder);
        if (!PhonePaths.IsValidName(name)) throw new UnauthorizedAccessException(OutsideText);
        return folder + "/" + name;
    }

    public string? Parent(string path)
    {
        var root = Owner(path);
        return path == root.Path ? null : path[..path.LastIndexOf('/')];
    }

    public string FileName(string path)
    {
        var root = Owner(path);
        return path == root.Path ? root.Name : path[(path.LastIndexOf('/') + 1)..];
    }
}
