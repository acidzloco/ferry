using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>The same behaviour from every IFileSystem: the server and queue rely on exactly this.</summary>
public abstract class FileSystemContractTests : IDisposable
{
    protected abstract IFileSystem Fs { get; }
    protected abstract string Root { get; }
    public virtual void Dispose() { }

    private string P(params string[] parts) => parts.Aggregate(Root, Fs.Combine);

    private void Write(string path, byte[] data)
    {
        using var s = Fs.OpenWrite(path, FsWriteMode.Truncate);
        s.Write(data);
    }

    private byte[] Read(string path, long offset = 0)
    {
        using var s = Fs.OpenRead(path, offset);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    [Fact]
    public void Stat_file_folder_and_missing()
    {
        Fs.CreateFolder(P("d"));
        Write(P("d", "a.bin"), [1, 2, 3]);
        var file = Fs.Stat(P("d", "a.bin"))!;
        Assert.False(file.IsFolder);
        Assert.Equal(3, file.Size);
        Assert.Equal("a.bin", file.Name);
        Assert.NotNull(file.ModifiedUtc);
        Assert.True(Fs.Stat(P("d"))!.IsFolder);
        Assert.Null(Fs.Stat(P("nope")));
        Assert.Null(Fs.Stat(P("d", "nope", "deeper")));
    }

    [Fact]
    public void List_shows_files_and_folders()
    {
        Fs.CreateFolder(P("d", "sub"));
        Write(P("d", "x.txt"), [1]);
        var names = Fs.List(P("d")).Select(e => (e.Name, e.IsFolder)).OrderBy(t => t.Name).ToList();
        Assert.Equal([("sub", true), ("x.txt", false)], names);
        Assert.Equal(P("d", "x.txt"), Fs.List(P("d")).Single(e => e.Name == "x.txt").Path);
    }

    [Fact]
    public void List_of_missing_folder_throws()
    {
        Assert.Throws<DirectoryNotFoundException>(() => Fs.List(P("missing")));
    }

    [Fact]
    public void Create_folder_makes_parents_and_is_idempotent()
    {
        Fs.CreateFolder(P("a", "b", "c"));
        Fs.CreateFolder(P("a", "b", "c"));
        Assert.True(Fs.Stat(P("a", "b"))!.IsFolder);
    }

    [Fact]
    public void Write_modes_and_read_at_offset()
    {
        Write(P("f"), [1, 2, 3]);
        using (var s = Fs.OpenWrite(P("f"), FsWriteMode.Append)) s.Write([4, 5]);
        Assert.Equal([1, 2, 3, 4, 5], Read(P("f")));
        Assert.Equal([4, 5], Read(P("f"), 3));
        Write(P("f"), [9]);
        Assert.Equal([9], Read(P("f")));
        Assert.Throws<IOException>(() => Fs.OpenWrite(P("f"), FsWriteMode.CreateNew).Dispose());
        using (var s = Fs.OpenWrite(P("new"), FsWriteMode.CreateNew)) s.Write([7]);
        Assert.Equal([7], Read(P("new")));
    }

    [Fact]
    public void Write_at_offset_keeps_the_first_bytes_and_creates_missing_files()
    {
        Write(P("f"), [1, 2, 3, 4, 5]);
        using (var s = Fs.OpenWriteAt(P("f"), 2)) s.Write([8, 9]);
        Assert.Equal([1, 2, 8, 9], Read(P("f")));
        using (var s = Fs.OpenWriteAt(P("g"), 0)) s.Write([6]);
        Assert.Equal([6], Read(P("g")));
    }

    [Fact]
    public void Writing_into_a_missing_folder_throws()
    {
        Assert.Throws<DirectoryNotFoundException>(() => Fs.OpenWrite(P("no", "f"), FsWriteMode.Truncate).Dispose());
    }

    [Fact]
    public void Open_read_of_missing_file_throws()
    {
        Assert.Throws<FileNotFoundException>(() => Fs.OpenRead(P("missing")).Dispose());
    }

    [Fact]
    public void Set_length_truncates()
    {
        Write(P("f"), [1, 2, 3, 4]);
        Fs.SetLength(P("f"), 2);
        Assert.Equal([1, 2], Read(P("f")));
    }

    [Fact]
    public void Delete_file_and_folders()
    {
        Fs.CreateFolder(P("d", "e"));
        Write(P("d", "e", "f"), [1]);
        Assert.ThrowsAny<IOException>(() => Fs.DeleteFolder(P("d"), recursive: false));
        Fs.DeleteFile(P("d", "e", "f"));
        Assert.Null(Fs.Stat(P("d", "e", "f")));
        Fs.DeleteFolder(P("d"), recursive: true);
        Assert.Null(Fs.Stat(P("d")));
    }

    [Fact]
    public void Move_with_and_without_overwrite()
    {
        Write(P("a"), [1]);
        Write(P("b"), [2]);
        Assert.ThrowsAny<IOException>(() => Fs.Move(P("a"), P("b"), overwrite: false));
        Fs.Move(P("a"), P("b"), overwrite: true);
        Assert.Null(Fs.Stat(P("a")));
        Assert.Equal([1], Read(P("b")));
        Fs.CreateFolder(P("dir"));
        Write(P("dir", "x"), [3]);
        Fs.Move(P("dir"), P("dir2"), overwrite: false);
        Assert.Equal([3], Read(P("dir2", "x")));
    }

    [Fact]
    public void Path_helpers()
    {
        var p = P("d", "file.bin");
        Assert.Equal("file.bin", Fs.FileName(p));
        Assert.Equal(P("d"), Fs.Parent(p));
    }
}

public sealed class LocalDiskFileSystemTests : FileSystemContractTests
{
    private readonly TempDir _dir = new();
    protected override IFileSystem Fs => LocalDiskFileSystem.Instance;
    protected override string Root => _dir.Path;
    public override void Dispose() => _dir.Dispose();

    [Fact]
    public void A_file_being_read_cannot_be_truncated_or_deleted_underneath()
    {
        var path = _dir.Combine("big.pkg");
        File.WriteAllBytes(path, new byte[1000]);
        using var reader = Fs.OpenRead(path);
        Assert.ThrowsAny<IOException>(() => Fs.OpenWriteAt(path, 0).Dispose());
        Assert.ThrowsAny<IOException>(() => Fs.OpenWrite(path, FsWriteMode.Truncate).Dispose());
        Assert.ThrowsAny<IOException>(() => Fs.DeleteFile(path));
        Assert.Equal(1000, new FileInfo(path).Length);
        using var second = Fs.OpenRead(path); // two downloads of the same file are fine
    }

    [Fact]
    public void Junction_is_a_link_with_a_target()
    {
        Directory.CreateDirectory(_dir.Combine("target"));
        Assert.True(TestLinks.CreateDirectoryLink(_dir.Combine("link"), _dir.Combine("target")));
        Assert.True(Fs.Stat(_dir.Combine("link"))!.IsLink);
        Assert.False(Fs.Stat(_dir.Combine("target"))!.IsLink);
        Assert.Equal(_dir.Combine("target"), Fs.ResolveLink(_dir.Combine("link")));
        Assert.Null(Fs.ResolveLink(_dir.Combine("target")));
    }
}

public sealed class MemoryFileSystemTests : FileSystemContractTests
{
    protected override IFileSystem Fs { get; } = new MemoryFileSystem(@"M:\root");
    protected override string Root => @"M:\root";
}
