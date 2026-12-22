using Ferry.Core.Storage;

namespace Ferry.Core.Server;

/// <summary>
/// Maps FTP paths ("/a/b") onto a physical root folder and refuses anything that would leave it:
/// "..", drive letters, UNC paths, NUL bytes, and links pointing outside the root. Also refuses names Windows treats
/// specially: device names (CON, NUL, COM1, "CON.txt"…) and names ending in a dot or space (Windows strips those, so
/// "secret." would quietly mean "secret").
/// </summary>
public sealed class VirtualFileSystem
{
    /// <summary>Characters Windows doesn't allow in a name (&lt;&gt;"|?* and control characters); ':' and the separators
    /// are handled separately.</summary>
    private static readonly System.Buffers.SearchValues<char> ForbiddenInName = System.Buffers.SearchValues.Create(
        OperatingSystem.IsWindows() ? "<>\"|?*" + string.Concat(Enumerable.Range(1, 31).Select(c => (char)c)) : "");

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root;
    private readonly string _rootWithSeparator;
    private readonly IFileSystem _fs;
    private readonly bool _saf;

    public VirtualFileSystem(string rootPath, IFileSystem? fileSystem = null)
    {
        _fs = fileSystem ?? LocalDiskFileSystem.Instance;
        _saf = PhonePaths.IsSaf(rootPath);
        if (_saf)
        {
            // A granted Android storage tree: paths are "saf:<key>/a/b" and the file system owns the '/' separator.
            if (_fs is not (SafFileSystem or CompositeFileSystem))
                throw new ArgumentException("A saf: folder can only be served by the phone storage file system.");
            _root = rootPath.Length > 1 ? rootPath.TrimEnd('/') : rootPath;
            _rootWithSeparator = _root + "/";
        }
        else
        {
            _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            // A drive root ("E:\") keeps its separator after trimming, so don't add a second one.
            _rootWithSeparator = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
        }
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
            if (seg.EndsWith('.') || seg.EndsWith(' ') || IsDeviceName(seg) || seg.AsSpan().ContainsAny(ForbiddenInName)) return false;
            if (!PhonePaths.IsValidName(seg)) return false; // SAF rules too: no control characters, no ':', no '\\'
            segments.Add(seg);
        }

        string physical;
        try
        {
            physical = Combine(segments);
        }
        catch (UnauthorizedAccessException)
        {
            return false; // the file system refused (a name its provider can't take)
        }
        if (!_saf) physical = Path.GetFullPath(physical);
        if (!IsInsideRoot(physical) || !SegmentsAllowed(segments)) return false;

        physicalPath = physical;
        virtualPath = "/" + string.Join('/', segments);
        return true;
    }

    /// <summary>The physical path of <paramref name="segments"/> under the root: "saf:key/a/b" through the file system's
    /// own <see cref="IFileSystem.Combine"/> for a SAF tree, a joined path (then normalised by Path.GetFullPath) otherwise.</summary>
    private string Combine(List<string> segments)
    {
        if (!_saf) return segments.Count == 0 ? _root : Path.Combine([_root, .. segments]);
        var p = _root;
        foreach (var s in segments) p = _fs.Combine(p, s);
        return p;
    }

    /// <summary>True when <paramref name="physicalPath"/> is the root itself (FtpSession: DELE/RMD on the root is refused).</summary>
    public bool IsRoot(string physicalPath) => string.Equals(physicalPath, _root, PathComparison);

    public bool TryChangeDirectory(string ftpPath)
    {
        if (!TryResolve(ftpPath, out var physical, out var virt) || _fs.Stat(physical) is not { IsFolder: true }) return false;
        Cwd = virt;
        return true;
    }

    /// <summary>CON, PRN, AUX, NUL, CONIN$, CONOUT$, COM0-9, LPT0-9 (also ¹²³), with any extension or trailing spaces.</summary>
    internal static bool IsDeviceName(string segment)
    {
        var dot = segment.IndexOf('.');
        var stem = (dot < 0 ? segment : segment[..dot]).TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return true;
        return stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³');
    }

    private bool IsInsideRoot(string fullPath) =>
        string.Equals(fullPath, _root, PathComparison)
        || fullPath.StartsWith(_rootWithSeparator, PathComparison);

    /// <summary>Each existing step of the path is neither a protected operating-system item (Windows: Hidden + System,
    /// like desktop.ini — hidden from listings, so refused by name too) nor a link leading outside the root.</summary>
    private bool SegmentsAllowed(List<string> segments)
    {
        var current = _root;
        foreach (var seg in segments)
        {
            current = _fs.Combine(current, seg);
            if (_fs.Stat(current) is not { } entry) return true; // nothing further exists, so nothing further can be a link
            if (entry.IsProtected) return false;
            if (!entry.IsLink) continue;
            var target = _fs.ResolveLink(current);
            if (target == null) return false;
            if (!_saf) target = Path.GetFullPath(target);
            if (!IsInsideRoot(target)) return false;
        }
        return true;
    }
}
