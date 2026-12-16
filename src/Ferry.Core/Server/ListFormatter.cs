using System.Globalization;
using Ferry.Core.Storage;

namespace Ferry.Core.Server;

/// <summary>Directory listing lines: Unix "ls -l" style for LIST, RFC 3659 facts for MLSD/MLST. Times are UTC.</summary>
public static class ListFormatter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string UnixLine(FileSystemInfo info) => UnixLine(LocalDiskFileSystem.ToEntry(info), DateTimeOffset.UtcNow);
    public static string UnixLine(FileSystemInfo info, DateTimeOffset now) => UnixLine(LocalDiskFileSystem.ToEntry(info), now);
    public static string MlsdLine(FileSystemInfo info) => MlsdLine(LocalDiskFileSystem.ToEntry(info));

    public static string UnixLine(FsEntry e, DateTimeOffset now)
    {
        var size = e.IsFolder ? 4096 : e.Size;
        var modified = new DateTimeOffset(e.ModifiedUtc ?? DateTime.UnixEpoch, TimeSpan.Zero);
        var age = now - modified;
        var when = age >= TimeSpan.Zero && age < TimeSpan.FromDays(180)
            ? modified.ToString("MMM dd HH:mm", Inv)
            : modified.ToString("MMM dd  yyyy", Inv);
        var perms = e.IsFolder ? "drwxr-xr-x" : "-rw-r--r--";
        return $"{perms} 1 ferry ferry {size} {when} {e.Name}";
    }

    public static string MlsdLine(FsEntry e) => MlsdFacts(e) + " " + e.Name;

    public static string MlsdFacts(FsEntry e)
    {
        var modify = (e.ModifiedUtc ?? DateTime.UnixEpoch).ToString("yyyyMMddHHmmss", Inv);
        return e.IsFolder ? $"type=dir;modify={modify};" : $"type=file;size={e.Size};modify={modify};";
    }
}
