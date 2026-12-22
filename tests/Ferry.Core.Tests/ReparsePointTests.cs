using Ferry.Core.Ai;
using Ferry.Core.Server;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>Ruling: every reparse point counts as a link — including ones with no link target (OneDrive/cloud
/// placeholders, app-execution aliases). They are never followed, never read or written by name, and never listed.</summary>
public class ReparsePointTests
{
    /// <summary>A file that is a reparse point without a link target (the placeholder shape). Windows only.</summary>
    private static string Placeholder(TempDir dir, string name = "cloud.txt")
    {
        var path = dir.Combine(name);
        File.WriteAllText(path, "hello");
        Assert.True(TestLinks.CreateOtherReparsePoint(path), "could not mark the file as a reparse point");
        return path;
    }

    [Fact]
    public void A_reparse_point_without_a_link_target_is_a_link_and_nothing_else()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var path = Placeholder(dir);
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
        Assert.Null(new FileInfo(path).LinkTarget);

        var entry = LocalDiskFileSystem.Instance.Stat(path)!;
        Assert.True(entry.IsLink);
        Assert.Null(LocalDiskFileSystem.Instance.ResolveLink(path)); // nothing to resolve: it stays refused
        // A normal file next to it is not a link.
        File.WriteAllText(dir.Combine("plain.txt"), "x");
        Assert.False(LocalDiskFileSystem.Instance.Stat(dir.Combine("plain.txt"))!.IsLink);
    }

    [Fact]
    public void The_share_refuses_it_by_name_like_any_link_it_cannot_follow()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        Placeholder(dir);
        var vfs = new VirtualFileSystem(dir.Path);
        Assert.False(vfs.TryResolve("cloud.txt", out _, out _));
        Assert.True(vfs.TryResolve("/", out _, out _)); // the folder itself still works
    }

    [Fact]
    public void Ai_helpers_refuse_it_by_name_and_never_list_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var path = Placeholder(dir);
        File.WriteAllText(dir.Combine("ok.txt"), "x");
        var jail = new JailedFileSystem(() => [new AiFolder("Work", dir.Path, ReadOnly: false)]);

        Assert.ThrowsAny<UnauthorizedAccessException>(() => jail.OpenRead(path));
        Assert.ThrowsAny<UnauthorizedAccessException>(() => jail.Stat(path));
        Assert.Equal(["ok.txt"], jail.List(dir.Path).Select(e => e.Name).ToArray());
    }
}
