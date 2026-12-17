using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class FolderUsageTests
{
    [Fact]
    public void Counts_files_and_bytes_in_all_subfolders()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Combine("a", "b"));
        File.WriteAllBytes(dir.Combine("one.bin"), new byte[1000]);
        File.WriteAllBytes(dir.Combine("a", "two.bin"), new byte[2000]);
        File.WriteAllBytes(dir.Combine("a", "b", "three.bin"), new byte[3000]);
        var u = FolderUsage.Measure(dir.Path, CancellationToken.None);
        Assert.Equal(6000, u.Bytes);
        Assert.Equal(3, u.Files);
    }

    [Fact]
    public void Links_and_protected_items_are_not_counted()
    {
        // The same rule as the jail: what a user can't reach isn't their usage (and a link can't make it huge).
        using var dir = new TempDir();
        using var outside = new TempDir();
        File.WriteAllBytes(Path.Combine(outside.Path, "big.bin"), new byte[50_000]);
        File.WriteAllBytes(dir.Combine("mine.bin"), new byte[100]);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllBytes(dir.Combine("desktop.ini"), new byte[7_000]);
            File.SetAttributes(dir.Combine("desktop.ini"), FileAttributes.Hidden | FileAttributes.System);
        }
        Assert.True(TestLinks.CreateDirectoryLink(dir.Combine("link"), outside.Path));
        var u = FolderUsage.Measure(dir.Path, CancellationToken.None);
        Assert.Equal(100, u.Bytes);
        Assert.Equal(1, u.Files);
    }

    [Fact]
    public void A_missing_folder_measures_as_nothing()
    {
        var u = FolderUsage.Measure(Path.Combine(Path.GetTempPath(), "ferry-missing-" + Guid.NewGuid().ToString("N")), CancellationToken.None);
        Assert.Equal((0L, 0), (u.Bytes, u.Files));
    }
}
