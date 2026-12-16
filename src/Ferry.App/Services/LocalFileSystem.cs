namespace Ferry.App.Services;

public sealed record LocalEntry(string Name, string FullPath, bool IsDirectory, long Size, DateTime? Modified);

public static class LocalFileSystem
{
    // IgnoreInaccessible=false: a folder we may not read must fail, not look empty.
    private static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Ready drives ("This PC").</summary>
    public static IReadOnlyList<LocalEntry> Drives() =>
        DriveInfo.GetDrives().Where(d => d.IsReady).Select(d =>
        {
            var label = SafeLabel(d);
            var name = d.Name.TrimEnd('\\', '/');
            return new LocalEntry(string.IsNullOrEmpty(label) ? name : $"{label} ({name})", d.Name, true, 0, null);
        }).ToList();

    /// <summary>Lists a folder, hiding protected OS entries (Hidden + System). Throws if the folder can't be read.</summary>
    public static IReadOnlyList<LocalEntry> List(string dir) =>
        new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options)
            .Where(i => (i.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != (FileAttributes.Hidden | FileAttributes.System))
            .Select(i => i is FileInfo f
                ? new LocalEntry(f.Name, f.FullName, false, f.Length, f.LastWriteTime)
                : new LocalEntry(i.Name, i.FullName, true, 0, i.LastWriteTime))
            .ToList();

    private static string SafeLabel(DriveInfo d)
    {
        try { return d.VolumeLabel; } catch (IOException) { return ""; } catch (UnauthorizedAccessException) { return ""; }
    }
}
