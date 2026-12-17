using Ferry.Core.Push;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Push;

public class StagingScannerTests
{
    private sealed class Rig : IDisposable
    {
        public readonly TempDir Dir = new();
        public readonly FakeTimeProvider Time = new();
        public string Root => Dir.Combine("staging");
        public string RecordPath => Dir.Combine("record.json");
        public PushRecord Record;
        public StagingScanner Scanner;

        public Rig()
        {
            Directory.CreateDirectory(Root);
            Record = PushRecord.Load(RecordPath);
            Scanner = new StagingScanner(Root, Record, Time);
        }

        public void Reload()
        {
            Record = PushRecord.Load(RecordPath);
            Scanner = new StagingScanner(Root, Record, Time);
        }

        public string Put(string rel, int size = 100)
        {
            var p = Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, new byte[size]);
            return p;
        }

        public string[] Ready() => Scanner.Ready().Select(f => f.RelativePath).ToArray();
        public void Wait(double seconds) => Time.Advance(TimeSpan.FromSeconds(seconds));
        public void Dispose() => Dir.Dispose();
    }

    [Fact]
    public void Ignores_partials_tmp_dotfiles_and_hidden_system()
    {
        using var r = new Rig();
        r.Put("a.pkg");
        r.Put("b.ferrypart");
        r.Put("c.TMP");
        r.Put(".DS_Store");
        r.Put(".git/config");
        File.SetAttributes(r.Put("thumbs.db"), FileAttributes.Hidden | FileAttributes.System);
        File.SetAttributes(r.Put("hidden-only.bin"), FileAttributes.Hidden);
        r.Ready();
        r.Wait(5);
        Assert.Equal(["a.pkg", "hidden-only.bin"], r.Ready().Order().ToArray());
        Assert.True(StagingScanner.IsIgnored("x.ferrypart", FileAttributes.Normal));
        Assert.False(StagingScanner.IsIgnored("x.pkg", FileAttributes.Archive));
    }

    [Fact]
    public void Does_not_follow_a_junction_out_of_staging()
    {
        using var r = new Rig();
        var outside = r.Dir.Combine("outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "secret.txt"), new byte[10]);
        Assert.True(TestLinks.CreateDirectoryLink(Path.Combine(r.Root, "link"), outside));
        r.Put("mine.bin");
        r.Ready();
        r.Wait(5);
        Assert.Equal(["mine.bin"], r.Ready());
    }

    [Fact]
    public void Local_drop_is_ready_after_5_s_stable()
    {
        using var r = new Rig();
        var p = r.Put("a.bin");
        Assert.Empty(r.Ready());
        r.Wait(4.9);
        Assert.Empty(r.Ready());
        r.Wait(0.1);
        var f = Assert.Single(r.Scanner.Ready());
        Assert.Equal((p, "a.bin", 100L), (f.FullPath, f.RelativePath, f.Size));

        File.AppendAllText(p, "more"); // changed: the 5 s start again
        Assert.Empty(r.Ready());
        r.Wait(5);
        Assert.Equal(["a.bin"], r.Ready());
    }

    [Fact]
    public void Oldest_write_comes_first()
    {
        using var r = new Rig();
        File.SetLastWriteTimeUtc(r.Put("new.bin"), new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(r.Put("old.bin"), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        r.Ready();
        r.Wait(5);
        Assert.Equal(["old.bin", "new.bin"], r.Ready());
    }

    [Fact]
    public void Open_file_is_not_ready()
    {
        using var r = new Rig();
        var p = r.Put("a.bin");
        r.Ready();
        r.Wait(5);
        using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.Empty(r.Ready());
        Assert.Equal(["a.bin"], r.Ready());
    }

    [Fact]
    public void Server_upload_waits_for_completed_and_stability()
    {
        using var r = new Rig();
        var p = r.Put("phone/v.mp4");
        r.Scanner.OnServerWrite(new FileWriteEvent(p, FileWriteStage.Started));
        r.Ready();
        r.Wait(60);
        Assert.Empty(r.Ready()); // still being written, however long it stays the same
        r.Scanner.OnServerWrite(new FileWriteEvent(p, FileWriteStage.Completed));
        Assert.Empty(r.Ready());
        r.Wait(5);
        Assert.Equal(["phone/v.mp4"], r.Ready());
        r.Scanner.OnServerWrite(new FileWriteEvent(r.Dir.Combine("elsewhere.bin"), FileWriteStage.Started)); // ignored
    }

    [Fact]
    public void Incomplete_upload_is_held_across_a_rescan_and_a_reload()
    {
        using var r = new Rig();
        var p = r.Put("v.mp4");
        r.Scanner.OnServerWrite(new FileWriteEvent(p, FileWriteStage.Started));
        r.Scanner.OnServerWrite(new FileWriteEvent(p, FileWriteStage.Incomplete));
        r.Ready();
        r.Wait(30);
        Assert.Empty(r.Ready());
        Assert.Equal(["v.mp4"], r.Scanner.Held().Select(f => f.RelativePath));
        r.Reload(); // Ferry restarted
        r.Ready();
        r.Wait(30);
        Assert.Empty(r.Ready());
        Assert.Single(r.Scanner.Held());
        File.AppendAllText(p, "x"); // changed outside an upload: still held until an upload completes or Push anyway
        r.Ready();
        r.Wait(30);
        Assert.Empty(r.Ready());

        r.Scanner.OnServerWrite(new FileWriteEvent(p, FileWriteStage.Started)); // the phone resumes and finishes
        r.Scanner.OnServerWrite(new FileWriteEvent(p, FileWriteStage.Completed));
        r.Ready();
        r.Wait(5);
        Assert.Equal(["v.mp4"], r.Ready());
        Assert.Empty(r.Scanner.Held());
    }

    [Fact]
    public void Push_anyway_releases_a_held_file()
    {
        using var r = new Rig();
        var p = r.Put("v.mp4");
        r.Scanner.OnServerWrite(new FileWriteEvent(p, FileWriteStage.Incomplete));
        r.Ready();
        r.Wait(5);
        Assert.Empty(r.Ready());
        r.Scanner.PushAnyway("v.mp4");
        Assert.Equal(["v.mp4"], r.Ready());
        Assert.Null(PushRecord.Load(r.RecordPath).Get("v.mp4")); // the hold is gone for good
    }

    [Fact]
    public void Sent_or_skipped_version_is_not_ready_until_it_changes()
    {
        using var r = new Rig();
        var a = r.Put("a.bin");
        var b = r.Put("b.bin");
        var c = r.Put("c.bin");
        PushEntry Mark(string path, PushMark m)
        {
            var fi = new FileInfo(path);
            return new PushEntry(fi.Name, fi.Length, fi.LastWriteTimeUtc, m, DateTimeOffset.UnixEpoch, null);
        }
        r.Record.Set(Mark(a, PushMark.Sent));
        r.Record.Set(Mark(b, PushMark.Skipped));
        r.Record.Set(Mark(c, PushMark.InProgress)); // Ferry closed mid-file: still to do
        r.Ready();
        r.Wait(5);
        Assert.Equal(["c.bin"], r.Ready());
        File.AppendAllText(a, "v2");
        r.Ready();
        r.Wait(5);
        Assert.Equal(["a.bin", "c.bin"], r.Ready().Order().ToArray());
    }

    [Fact]
    public void Pending_counts_files_still_settling()
    {
        using var r = new Rig();
        r.Put("a.bin");
        r.Put("b.bin");
        Assert.Empty(r.Ready());
        Assert.Equal(2, r.Scanner.Pending);
        r.Wait(5);
        Assert.Equal(2, r.Ready().Length);
        Assert.Equal(0, r.Scanner.Pending);
    }

    [Fact]
    public void Asked_version_is_ready_so_the_question_comes_back_after_a_restart()
    {
        using var r = new Rig();
        var fi = new FileInfo(r.Put("a.bin"));
        r.Record.Set(new PushEntry("a.bin", fi.Length, fi.LastWriteTimeUtc, PushMark.Asked, DateTimeOffset.UnixEpoch, null));
        r.Ready();
        r.Wait(5);
        Assert.Equal(["a.bin"], r.Ready());
    }
}
