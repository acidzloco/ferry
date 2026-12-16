using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class ListFormatterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Unix_line_recent_file_shows_time()
    {
        using var dir = new TempDir();
        var f = dir.Combine("a.txt");
        File.WriteAllBytes(f, new byte[1234]);
        File.SetLastWriteTimeUtc(f, new DateTime(2026, 12, 1, 10, 5, 0, DateTimeKind.Utc));
        var line = ListFormatter.UnixLine(new FileInfo(f), Now);
        Assert.StartsWith("-rw-r--r-- 1 ferry ferry", line);
        Assert.EndsWith("1234 Dec 01 10:05 a.txt", line);
    }

    [Fact]
    public void Unix_line_old_file_shows_year_and_dir_flag()
    {
        using var dir = new TempDir();
        var d = Directory.CreateDirectory(dir.Combine("lama"));
        Directory.SetLastWriteTimeUtc(d.FullName, new DateTime(2024, 3, 9, 8, 0, 0, DateTimeKind.Utc));
        var line = ListFormatter.UnixLine(new DirectoryInfo(d.FullName), Now);
        Assert.StartsWith("drwxr-xr-x", line);
        Assert.EndsWith("Mar 09  2024 lama", line);
    }

    [Fact]
    public void Mlsd_line_for_dir_and_unicode_file()
    {
        using var dir = new TempDir();
        var d = Directory.CreateDirectory(dir.Combine("sub"));
        Assert.StartsWith("type=dir;", ListFormatter.MlsdLine(d));
        var f = dir.Combine("lagu raya.mp3");
        File.WriteAllBytes(f, new byte[7]);
        File.SetLastWriteTimeUtc(f, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Assert.Equal("type=file;size=7;modify=20260102030405; lagu raya.mp3", ListFormatter.MlsdLine(new FileInfo(f)));
    }
}
