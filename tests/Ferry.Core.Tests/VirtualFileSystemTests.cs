using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class VirtualFileSystemTests
{
    [Theory]
    [InlineData("../x")]
    [InlineData("/../x")]
    [InlineData("a/../../x")]
    [InlineData("..\\x")]
    [InlineData("C:\\Windows")]
    [InlineData("/C:/Windows")]
    [InlineData("a\0b")]
    [InlineData("\\\\server\\share")]
    public void Escape_attempts_are_rejected(string path)
    {
        using var dir = new TempDir();
        var vfs = new VirtualFileSystem(dir.Path);
        Assert.False(vfs.TryResolve(path, out _, out _));
    }

    [Fact]
    public void Dot_dot_inside_root_resolves()
    {
        using var dir = new TempDir();
        var vfs = new VirtualFileSystem(dir.Path);
        Assert.True(vfs.TryResolve("sub/../file.txt", out var phys, out var virt));
        Assert.Equal(Path.Combine(dir.Path, "file.txt"), phys);
        Assert.Equal("/file.txt", virt);
    }

    [Fact]
    public void Root_resolves_to_root()
    {
        using var dir = new TempDir();
        var vfs = new VirtualFileSystem(dir.Path);
        Assert.True(vfs.TryResolve("/", out var phys, out var virt));
        Assert.Equal(Path.GetFullPath(dir.Path), Path.GetFullPath(phys));
        Assert.Equal("/", virt);
    }

    [Fact]
    public void Change_directory_and_back()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Combine("sub"));
        var vfs = new VirtualFileSystem(dir.Path);
        Assert.True(vfs.TryChangeDirectory("sub"));
        Assert.Equal("/sub", vfs.Cwd);
        Assert.True(vfs.TryResolve("a.txt", out var phys, out _));
        Assert.Equal(Path.Combine(dir.Path, "sub", "a.txt"), phys);
        Assert.True(vfs.TryChangeDirectory(".."));
        Assert.Equal("/", vfs.Cwd);
        Assert.False(vfs.TryChangeDirectory(".."));
        Assert.Equal("/", vfs.Cwd);
    }

    [Fact]
    public void Change_to_missing_directory_fails()
    {
        using var dir = new TempDir();
        var vfs = new VirtualFileSystem(dir.Path);
        Assert.False(vfs.TryChangeDirectory("nope"));
        Assert.Equal("/", vfs.Cwd);
    }

    [Fact]
    public void Link_pointing_outside_root_is_rejected()
    {
        using var root = new TempDir();
        using var outside = new TempDir();
        Assert.True(TestLinks.CreateDirectoryLink(root.Combine("link"), outside.Path), "could not create junction/symlink");
        var vfs = new VirtualFileSystem(root.Path);
        Assert.False(vfs.TryResolve("link/x", out _, out _));
        Assert.False(vfs.TryChangeDirectory("link"));
    }

    [Fact]
    public void Whole_drive_as_root_works()
    {
        using var dir = new TempDir();
        var driveRoot = Path.GetPathRoot(dir.Path)!; // e.g. C:\
        var vfs = new VirtualFileSystem(driveRoot);
        var rel = Path.GetRelativePath(driveRoot, dir.Path).Replace('\\', '/');
        Assert.True(vfs.TryResolve("/" + rel, out var phys, out var virt));
        Assert.Equal(Path.GetFullPath(dir.Path), phys);
        Assert.Equal("/" + rel, virt);
        Assert.True(vfs.TryChangeDirectory("/" + rel));
        Assert.False(vfs.TryResolve("/../x", out _, out _));
    }
}
