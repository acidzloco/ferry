namespace Ferry.Core.Server;

/// <summary>How much a shared folder holds, counted the way the server lets a user reach it: links are not followed
/// and protected operating-system items (Windows: Hidden + System) are left out. Report only.</summary>
public static class FolderUsage
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // links and junctions: not followed, not counted
        ReturnSpecialDirectories = false,
    };

    public static (long Bytes, int Files) Measure(string root, CancellationToken ct)
    {
        if (!Directory.Exists(root)) return (0, 0);
        long bytes = 0;
        var files = 0;
        var dir = new DirectoryInfo(root);
        try
        {
            foreach (var f in dir.EnumerateFiles("*", Options))
            {
                ct.ThrowIfCancellationRequested();
                if (Protected(f) || UnderProtected(f, dir)) continue;
                bytes += f.Length;
                files++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* folder vanished mid-count: report what was seen */ }
        return (bytes, files);
    }

    private static bool Protected(FileSystemInfo i) =>
        i.Attributes.HasFlag(FileAttributes.Hidden) && i.Attributes.HasFlag(FileAttributes.System);

    private static bool UnderProtected(FileInfo f, DirectoryInfo root)
    {
        for (var d = f.Directory; d != null && d.FullName.Length > root.FullName.Length; d = d.Parent)
            if (Protected(d)) return true;
        return false;
    }
}
