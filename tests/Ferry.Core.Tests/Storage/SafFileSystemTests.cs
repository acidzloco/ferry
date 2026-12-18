using Ferry.Core.Remote;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Storage;

public class SafFileSystemTests
{
    private const string Root = "saf:k1";
    private readonly FakeSafDocuments _docs = new();
    private SafFileSystem Fs() => new(Root, FakeSafDocuments.Tree, _docs, "Download");

    private static void Put(IFileSystem fs, string path, byte[] bytes)
    {
        using var w = fs.OpenWrite(path, FsWriteMode.Truncate);
        w.Write(bytes);
    }

    private static byte[] Read(IFileSystem fs, string path, long offset = 0)
    {
        using var r = fs.OpenRead(path, offset);
        using var m = new MemoryStream();
        r.CopyTo(m);
        return m.ToArray();
    }

    [Fact]
    public void A_case_only_clash_on_a_case_insensitive_folder_counts_as_existing()
    {
        _docs.CaseInsensitive = true;
        var fs = Fs();
        Put(fs, "saf:k1/img_0001.jpg", [1]);
        Assert.NotNull(fs.Stat("saf:k1/IMG_0001.JPG")); // the queue asks Overwrite/Skip/Rename instead of the provider renaming
    }

    [Fact]
    public void A_rename_the_provider_deduplicates_is_a_clash_and_keeps_the_source_name()
    {
        _docs.Dedupe = true;
        var fs = Fs();
        Put(fs, "saf:k1/f.bin.ferrypart", [1, 2]);
        _docs.AddHidden("f.bin");
        Assert.Throws<IOException>(() => fs.Move("saf:k1/f.bin.ferrypart", "saf:k1/f.bin", overwrite: true));
        Assert.Equal(["f.bin.ferrypart"], _docs.Names());
    }

    [Fact]
    public void Without_wt_truncating_an_existing_file_replaces_it_with_a_fresh_one()
    {
        _docs.NoTruncate = true;
        var fs = Fs();
        Put(fs, "saf:k1/a.bin", [1, 2, 3]);
        Put(fs, "saf:k1/a.bin", [9]);
        Assert.Equal(new byte[] { 9 }, _docs.Bytes("a.bin"));
        Assert.Equal(["a.bin"], _docs.Names());
    }

    [Fact]
    public void An_unmounted_folder_fails_with_the_access_message()
    {
        var fs = Fs();
        Put(fs, "saf:k1/a.bin", [1]);
        _docs.Unmounted = true; // SD card out
        var e = Assert.Throws<UnauthorizedAccessException>(() => fs.Stat("saf:k1/a.bin"));
        Assert.Equal("Ferry no longer has access to Download.", e.Message);
    }

    [Fact]
    public void Write_list_read_rename_delete_round_trip()
    {
        var fs = Fs();
        fs.CreateFolder("saf:k1/clips/2026");
        Put(fs, "saf:k1/clips/2026/a.mkv", [1, 2, 3]);
        var entry = Assert.Single(fs.List("saf:k1/clips/2026"));
        Assert.Equal(("a.mkv", "saf:k1/clips/2026/a.mkv", false, 3L), (entry.Name, entry.Path, entry.IsFolder, entry.Size));
        Assert.False(entry.IsProtected);
        Assert.Equal(new byte[] { 2, 3 }, Read(fs, "saf:k1/clips/2026/a.mkv", 1));
        fs.Move("saf:k1/clips/2026/a.mkv", "saf:k1/clips/2026/b.mkv", false);
        Assert.Null(fs.Stat("saf:k1/clips/2026/a.mkv"));
        Assert.Equal(3, fs.Stat("saf:k1/clips/2026/b.mkv")!.Size);
        fs.DeleteFile("saf:k1/clips/2026/b.mkv");
        Assert.Empty(fs.List("saf:k1/clips/2026"));
        fs.DeleteFolder("saf:k1/clips", recursive: true);
        Assert.Null(fs.Stat("saf:k1/clips"));
        Assert.True(fs.Stat(Root)!.IsFolder);
        Assert.Null(fs.ResolveLink("saf:k1/x"));
    }

    [Fact]
    public void A_provider_that_renames_a_new_file_is_a_clash_and_leaves_nothing_behind()
    {
        var fs = Fs();
        Put(fs, "saf:k1/a.txt", [1]);
        _docs.Dedupe = true;
        Assert.Throws<IOException>(() => fs.OpenWrite("saf:k1/a.txt", FsWriteMode.CreateNew).Dispose());
        // a race: the name appears between our check and the create — the provider's "a (1).txt" is removed again
        var raced = new SafFileSystem(Root, FakeSafDocuments.Tree, new RacingDocs(_docs, "b.txt"), "Download");
        Assert.Throws<IOException>(() => raced.OpenWrite("saf:k1/b.txt", FsWriteMode.CreateNew).Dispose());
        Assert.Equal(["a.txt", "b.txt"], _docs.Names());
        Assert.Equal(new byte[] { 1 }, _docs.Bytes("a.txt"));
    }

    /// <summary>Creates the file just before Ferry does, so the provider de-duplicates Ferry's create.</summary>
    private sealed class RacingDocs(FakeSafDocuments inner, string name) : ISafDocuments
    {
        public SafDoc Root(string t) => inner.Root(t);
        public IReadOnlyList<SafDoc> Children(string t, string f) => inner.Children(t, f);
        public SafDoc Create(string t, string p, string n, bool folder)
        {
            if (n == name && inner.Find(name) == null) inner.Create(t, p, n, folder);
            return inner.Create(t, p, n, folder);
        }
        public Stream Open(string t, string d, SafOpen m) => inner.Open(t, d, m);
        public SafDoc Rename(string t, string d, string n) => inner.Rename(t, d, n);
        public void Delete(string t, string d) => inner.Delete(t, d);
        public string? Move(string t, string d, string f, string to) => inner.Move(t, d, f, to);
    }

    [Fact]
    public void Resume_write_keeps_the_first_bytes_and_truncates_after_them()
    {
        var fs = Fs();
        Put(fs, "saf:k1/a.part", Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray());
        using (var w = fs.OpenWriteAt("saf:k1/a.part", 400)) w.Write(new byte[] { 9, 9 });
        var bytes = _docs.Bytes("a.part");
        Assert.Equal(402, bytes.Length);
        Assert.Equal(unchecked((byte)399), bytes[399]);
        Assert.Equal(new byte[] { 9, 9 }, bytes[400..]);
        using (var w = fs.OpenWriteAt("saf:k1/new.part", 0)) w.Write(new byte[] { 5 });
        Assert.Equal(new byte[] { 5 }, _docs.Bytes("new.part"));
    }

    [Fact]
    public void Without_rw_a_resume_write_says_resume_is_not_supported()
    {
        var fs = Fs();
        Put(fs, "saf:k1/a.part", new byte[100]);
        _docs.NoReadWrite = true;
        Assert.Throws<ResumeNotSupportedException>(() => fs.OpenWriteAt("saf:k1/a.part", 50).Dispose());
        Assert.Equal(100, _docs.Bytes("a.part").Length);
    }

    [Fact]
    public void Reading_from_an_offset_on_a_stream_that_cannot_seek_says_resume_is_not_supported()
    {
        var fs = Fs();
        Put(fs, "saf:k1/a.bin", new byte[100]);
        _docs.NoSeek = true;
        Assert.Throws<ResumeNotSupportedException>(() => fs.OpenRead("saf:k1/a.bin", 10).Dispose());
        Assert.Equal(100, Read(fs, "saf:k1/a.bin").Length); // from 0 it still reads
    }

    [Fact]
    public void A_revoked_folder_fails_with_a_clear_access_message()
    {
        var fs = Fs();
        Put(fs, "saf:k1/a.bin", [1]);
        _docs.Revoked = true;
        var e = Assert.Throws<UnauthorizedAccessException>(() => fs.List(Root));
        Assert.Equal("Ferry no longer has access to Download.", e.Message);
        Assert.Throws<UnauthorizedAccessException>(() => fs.OpenRead("saf:k1/a.bin").Dispose());
        Assert.Throws<UnauthorizedAccessException>(() => fs.Stat("saf:k1/a.bin"));
    }

    [Fact]
    public void A_file_deleted_behind_our_back_is_found_missing_after_one_rewalk()
    {
        var fs = Fs();
        fs.CreateFolder("saf:k1/x");
        Put(fs, "saf:k1/x/a.bin", [1]);
        Assert.NotNull(fs.Stat("saf:k1/x/a.bin")); // ids cached
        _docs.RemoveBehindOurBack("x");
        Assert.Null(fs.Stat("saf:k1/x/a.bin"));
        Assert.Throws<FileNotFoundException>(() => fs.OpenRead("saf:k1/x/a.bin").Dispose());
        fs.CreateFolder("saf:k1/x"); // recreated under a new id: found again
        Put(fs, "saf:k1/x/a.bin", [2]);
        Assert.Equal(new byte[] { 2 }, Read(fs, "saf:k1/x/a.bin"));
    }

    [Fact]
    public void Move_falls_back_to_copy_and_delete_when_the_provider_cannot_move()
    {
        var fs = Fs();
        fs.CreateFolder("saf:k1/a");
        fs.CreateFolder("saf:k1/b");
        Put(fs, "saf:k1/a/f.bin", [1, 2, 3]);
        _docs.NoMove = true;
        fs.Move("saf:k1/a/f.bin", "saf:k1/b/g.bin", false);
        Assert.Empty(_docs.Names("a"));
        Assert.Equal(new byte[] { 1, 2, 3 }, _docs.Bytes("b/g.bin"));
    }

    [Fact]
    public void Overwriting_rename_replaces_the_target()
    {
        var fs = Fs();
        Put(fs, "saf:k1/f.mkv", [1]);
        Put(fs, "saf:k1/f.mkv.ferrypart", [2, 2]);
        Assert.Throws<IOException>(() => fs.Move("saf:k1/f.mkv.ferrypart", "saf:k1/f.mkv", false));
        fs.Move("saf:k1/f.mkv.ferrypart", "saf:k1/f.mkv", true);
        Assert.Equal(["f.mkv"], _docs.Names());
        Assert.Equal(new byte[] { 2, 2 }, _docs.Bytes("f.mkv"));
    }

    [Fact]
    public void Paths_outside_its_root_are_refused()
    {
        var fs = Fs();
        Assert.Throws<UnauthorizedAccessException>(() => fs.Stat("saf:k1/../x"));
        Assert.Throws<UnauthorizedAccessException>(() => fs.Stat("saf:k2/x"));
    }
}
