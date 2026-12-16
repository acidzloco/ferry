namespace Ferry.Core.Server;

/// <summary>
/// Maps FTP paths ("/a/b") onto a physical root folder and refuses anything that would leave it:
/// "..", drive letters, UNC paths, NUL bytes, and links pointing outside the root.
/// </summary>
public sealed class VirtualFileSystem
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root;
    private readonly string _rootWithSeparator;

    public VirtualFileSystem(string rootPath)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        // A drive root ("E:\") keeps its separator after trimming, so don't add a second one.
        _rootWithSeparator = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
    }

    /// <summary>Current directory as a virtual path; always starts with "/".</summary>
    public string Cwd { get; private set; } = "/";

    public string RootPath => _root;

    public bool TryResolve(string ftpPath, out string physicalPath, out string virtualPath)
    {
        physicalPath = virtualPath = "";
        if (ftpPath.Contains('\0') || ftpPath.Contains(':') || ftpPath.StartsWith(@"\\", StringComparison.Ordinal))
            return false;

        var path = ftpPath.Replace('\\', '/');
        var segments = new List<string>();
        if (!path.StartsWith('/'))
            segments.AddRange(Cwd.Split('/', StringSplitOptions.RemoveEmptyEntries));

        foreach (var seg in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..")
            {
                if (segments.Count == 0) return false; // would climb above the root
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            if (seg.Trim('.', ' ').Length == 0) return false; // "...", " " etc. — Windows normalises these oddly
            segments.Add(seg);
        }

        var physical = segments.Count == 0 ? _root : Path.Combine([_root, .. segments]);
        physical = Path.GetFullPath(physical);
        if (!IsInsideRoot(physical) || !LinksStayInside(segments)) return false;

        physicalPath = physical;
        virtualPath = "/" + string.Join('/', segments);
        return true;
    }

    public bool TryChangeDirectory(string ftpPath)
    {
        if (!TryResolve(ftpPath, out var physical, out var virt) || !Directory.Exists(physical)) return false;
        Cwd = virt;
        return true;
    }

    private bool IsInsideRoot(string fullPath) =>
        string.Equals(fullPath, _root, PathComparison)
        || fullPath.StartsWith(_rootWithSeparator, PathComparison);

    private bool LinksStayInside(List<string> segments)
    {
        var current = _root;
        foreach (var seg in segments)
        {
            current = Path.Combine(current, seg);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (!info.Exists) return true; // nothing further exists, so nothing further can be a link
            if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target == null || !IsInsideRoot(Path.GetFullPath(target.FullName))) return false;
        }
        return true;
    }
}
