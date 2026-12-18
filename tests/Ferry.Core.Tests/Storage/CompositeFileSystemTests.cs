using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Storage;

public class CompositeFileSystemTests
{
    private readonly PathMemoryFileSystem _a = new("saf:k1", "saf:k1/docs");
    private readonly PathMemoryFileSystem _b = new("/storage/emulated/0");

    private CompositeFileSystem Composite() => new([new FsRoot("saf:k1", "Download", _a), new FsRoot("/storage/emulated/0", "Phone storage", _b)]);

    [Theory]
    [InlineData("saf:k1/../x")] [InlineData("saf:k1//x")] [InlineData("saf:k1/./x")] [InlineData("saf:k1/C:/x")]
    [InlineData("saf:k1/a\\b")] [InlineData("saf:k1/a\u0001b")] [InlineData("saf:k1/\u007f")] [InlineData("saf:k9/x")]
    [InlineData("saf:k1/")] [InlineData("saf:k1x/a")]
    [InlineData("/storage/emulated/0/../x")] [InlineData("/data/data/io.github.acidzloco.ferry/files/secrets.dat")] [InlineData("C:/x")]
    [InlineData("")] [InlineData("saf:")]
    public void Paths_outside_a_granted_root_are_refused(string path)
    {
        var fs = Composite();
        Assert.Throws<UnauthorizedAccessException>(() => fs.Stat(path));
        Assert.Throws<UnauthorizedAccessException>(() => fs.OpenWrite(path, FsWriteMode.Truncate));
        Assert.Throws<UnauthorizedAccessException>(() => fs.List(path));
        Assert.Throws<UnauthorizedAccessException>(() => fs.Parent(path));
    }

    [Fact]
    public void A_nul_inside_a_saf_path_is_refused()
    {
        var fs = Composite();
        Assert.Throws<UnauthorizedAccessException>(() => fs.Stat("saf:k1/a\0b"));
        Assert.Throws<UnauthorizedAccessException>(() => fs.Combine("saf:k1", "a\0b"));
    }

    [Theory]
    [InlineData("..")] [InlineData(".")] [InlineData("a/b")] [InlineData("a\\b")] [InlineData("")] [InlineData("C:")] [InlineData("x\u001f")] [InlineData("x\u0085")] [InlineData("\u009b")]
    public void Combine_refuses_names_that_would_leave_the_folder(string name) =>
        Assert.Throws<UnauthorizedAccessException>(() => Composite().Combine("saf:k1/docs", name));

    [Fact]
    public void A_path_under_a_folder_that_was_taken_away_says_access_was_lost()
    {
        var fs = new CompositeFileSystem([new FsRoot("/storage/emulated/0", "Phone storage", _b)],
            new Dictionary<string, string> { ["saf:k9"] = "Camera" });
        var e = Assert.Throws<UnauthorizedAccessException>(() => fs.OpenWriteAt("saf:k9/clip.mkv.ferrypart", 0));
        Assert.Equal("Ferry no longer has access to Camera.", e.Message);
        Assert.Equal(CompositeFileSystem.OutsideText, Assert.Throws<UnauthorizedAccessException>(() => fs.Stat("saf:k99/x")).Message);
        Assert.Equal(CompositeFileSystem.OutsideText, Assert.Throws<UnauthorizedAccessException>(() => fs.Stat("saf:k9/../x")).Message);
    }

    [Fact]
    public void Calls_reach_the_backend_that_owns_the_root()
    {
        var fs = Composite();
        using (var w = fs.OpenWrite(fs.Combine("saf:k1", "a.txt"), FsWriteMode.CreateNew)) w.Write("hi"u8);
        Assert.Contains("saf:k1/a.txt", _a.Paths);
        Assert.Equal("hi"u8.ToArray(), _a.Bytes("saf:k1/a.txt"));
        Assert.DoesNotContain(_b.Paths, p => p.EndsWith("a.txt", StringComparison.Ordinal));
        fs.CreateFolder("/storage/emulated/0/Download");
        Assert.Contains("/storage/emulated/0/Download", _b.Paths);
        Assert.Equal(["saf:k1/a.txt", "saf:k1/docs"], fs.List("saf:k1").Select(e => e.Path).Order());
    }

    [Fact]
    public void A_root_has_no_parent_and_parents_never_leave_it()
    {
        var fs = Composite();
        Assert.Equal("saf:k1/a", fs.Parent("saf:k1/a/b"));
        Assert.Equal("saf:k1", fs.Parent("saf:k1/a"));
        Assert.Null(fs.Parent("saf:k1"));
        Assert.Null(fs.Parent("/storage/emulated/0"));
        Assert.Equal("/storage/emulated/0", fs.Parent("/storage/emulated/0/x"));
        Assert.Equal("b", fs.FileName("saf:k1/a/b"));
        Assert.Equal("Download", fs.FileName("saf:k1"));
    }

    [Fact]
    public void Move_between_two_roots_is_refused_with_IOException()
    {
        var fs = Composite();
        using (fs.OpenWrite("saf:k1/a.txt", FsWriteMode.CreateNew)) { }
        Assert.Throws<IOException>(() => fs.Move("saf:k1/a.txt", "/storage/emulated/0/a.txt", false));
        fs.Move("saf:k1/a.txt", "saf:k1/b.txt", false);
        Assert.Contains("saf:k1/b.txt", _a.Paths);
    }

    [Fact]
    public void Roots_may_not_overlap()
    {
        var x = new PathMemoryFileSystem();
        Assert.Throws<ArgumentException>(() => new CompositeFileSystem([new FsRoot("/storage/emulated/0", "a", x), new FsRoot("/storage/emulated/0/DCIM", "b", x)]));
    }
}
