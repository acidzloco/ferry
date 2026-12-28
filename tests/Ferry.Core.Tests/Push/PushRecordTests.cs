using Ferry.Core.Push;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Push;

public class PushRecordTests
{
    private static readonly DateTime T1 = new(2026, 12, 17, 10, 0, 0, 123, DateTimeKind.Utc);

    [Fact]
    public void Round_trips_and_survives_reload()
    {
        using var dir = new TempDir();
        var path = dir.Combine("push", "site.json");
        var r = PushRecord.Load(path);
        r.Set(new PushEntry("games/a.pkg", 1000, T1.AddTicks(7), PushMark.Sent, DateTimeOffset.UnixEpoch, null));
        r.Set(new PushEntry("b.bin", 5, T1, PushMark.Incomplete, DateTimeOffset.UnixEpoch, "phone stopped"));
        r.Save();
        Assert.False(File.Exists(path + ".tmp"));

        var again = PushRecord.Load(path);
        Assert.Equal(new PushEntry("games/a.pkg", 1000, T1.AddTicks(7), PushMark.Sent, DateTimeOffset.UnixEpoch, null), again.Get("GAMES\\A.pkg"));
        Assert.Equal(PushMark.Incomplete, again.Get("b.bin")!.Mark);
        again.Remove("b.bin");
        again.Save();
        Assert.Null(PushRecord.Load(path).Get("b.bin"));
    }

    [Fact]
    public void Save_waits_out_a_brief_lock_on_the_file()
    {
        // Antivirus or the search indexer often has a just-written file open for a moment; the replace must not fail.
        using var dir = new TempDir();
        var path = dir.Combine("site.json");
        var r = PushRecord.Load(path);
        r.Save();
        r.Set(new PushEntry("a.pkg", 1000, T1, PushMark.Sent, DateTimeOffset.UnixEpoch, null));
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        // A thread of its own: on a busy machine the pool can let go of the file later than Save waits for it.
        var release = new Thread(() => { Thread.Sleep(150); reader.Dispose(); });
        release.Start();
        r.Save();
        release.Join();
        Assert.Equal(PushMark.Sent, PushRecord.Load(path).Get("a.pkg")!.Mark);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Version_change_means_no_mark()
    {
        using var dir = new TempDir();
        var r = PushRecord.Load(dir.Combine("s.json"));
        r.Set(new PushEntry("a.bin", 1000, T1, PushMark.Sent, DateTimeOffset.UnixEpoch, null));
        Assert.Equal(PushMark.Sent, r.GetVersion("a.bin", 1000, T1)?.Mark);
        Assert.Null(r.GetVersion("a.bin", 1001, T1));
        Assert.Null(r.GetVersion("a.bin", 1000, T1.AddSeconds(1)));
        Assert.NotNull(r.Get("a.bin")); // the earlier version is still known (it tells Ferry the PS5 copy is its own)
    }

    [Fact]
    public void Missing_or_damaged_file_loads_empty()
    {
        using var dir = new TempDir();
        Assert.Null(PushRecord.Load(dir.Combine("none.json")).Get("a"));
        File.WriteAllText(dir.Combine("bad.json"), "{ not json");
        Assert.Null(PushRecord.Load(dir.Combine("bad.json")).Get("a"));
    }

    [Theory]
    [InlineData("PS5:Pro?", "PS5_Pro_")]
    [InlineData("CON", "CON_")]
    [InlineData("lpt1", "lpt1_")]
    [InlineData("PS5. ", "PS5")]
    [InlineData("", "PS5")]
    [InlineData(" .. ", "PS5")]
    [InlineData("Ruang Tamu", "Ruang Tamu")]
    public void Sanitize(string name, string expected) => Assert.Equal(expected, StagingPaths.Sanitize(name));

    [Fact]
    public void Default_staging_folder_is_under_C_FerryStaging() =>
        Assert.Equal(@"C:\FerryStaging\PS5_Pro", StagingPaths.DefaultFor("PS5/Pro"));
}
