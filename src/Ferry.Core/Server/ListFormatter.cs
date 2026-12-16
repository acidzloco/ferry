using System.Globalization;

namespace Ferry.Core.Server;

/// <summary>Directory listing lines: Unix "ls -l" style for LIST, RFC 3659 facts for MLSD/MLST. Times are UTC.</summary>
public static class ListFormatter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string UnixLine(FileSystemInfo info) => UnixLine(info, DateTimeOffset.UtcNow);

    public static string UnixLine(FileSystemInfo info, DateTimeOffset now)
    {
        var isDir = info is DirectoryInfo;
        var size = isDir ? 4096 : ((FileInfo)info).Length;
        var modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        var age = now - modified;
        var when = age >= TimeSpan.Zero && age < TimeSpan.FromDays(180)
            ? modified.ToString("MMM dd HH:mm", Inv)
            : modified.ToString("MMM dd  yyyy", Inv);
        var perms = isDir ? "drwxr-xr-x" : "-rw-r--r--";
        return $"{perms} 1 ferry ferry {size} {when} {info.Name}";
    }

    public static string MlsdLine(FileSystemInfo info) => MlsdFacts(info) + " " + info.Name;

    public static string MlsdFacts(FileSystemInfo info)
    {
        var modify = info.LastWriteTimeUtc.ToString("yyyyMMddHHmmss", Inv);
        return info is DirectoryInfo
            ? $"type=dir;modify={modify};"
            : $"type=file;size={((FileInfo)info).Length};modify={modify};";
    }
}
