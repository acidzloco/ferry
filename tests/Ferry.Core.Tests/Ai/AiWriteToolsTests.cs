using System.Diagnostics;
using Ferry.Core.Ai;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;

namespace Ferry.Core.Tests.Ai;

public class AiWriteToolsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static async Task WaitUntilAsync(Func<bool> cond, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(5); }
    }

    private static AiHelpersFixture Setup()
    {
        var f = new AiHelpersFixture();
        File.WriteAllText(Path.Combine(f.Work, "a.txt"), "A");
        Directory.CreateDirectory(Path.Combine(f.Work, "sub"));
        f.Remote.Files["/data/ferry/r.bin"] = [1, 2, 3];
        return f;
    }

    private static void Allow(AiHelpersFixture f) => f.Approver.Write = (_, _) => Task.FromResult(AiDecision.Allow);

    /// <summary>A popup that stays open until the test answers it.</summary>
    private static TaskCompletionSource<AiDecision> Hold(AiHelpersFixture f)
    {
        var tcs = new TaskCompletionSource<AiDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Approver.Write = (_, ct) => tcs.Task.WaitAsync(ct);
        return tcs;
    }

    private static async Task IdleAsync(AiHelpersFixture f)
    {
        foreach (var (_, q) in f.Conns.Queues) await q.WhenIdleAsync(Ct);
    }

    private static Task<AiWriteResult> Call(AiHelpersFixture f, string tool, AiCaller? c = null, string? rid = null, CancellationToken ct = default) => tool switch
    {
        "upload" => f.Helpers.QueueUploadAsync(c ?? f.Caller, "local:Work", "a.txt", "site:Box", "/", rid, ct),
        "download" => f.Helpers.QueueDownloadAsync(c ?? f.Caller, "site:Box", "r.bin", "local:Work", "/", rid, ct),
        "mkdir-local" => f.Helpers.MkdirAsync(c ?? f.Caller, "local:Work", "newdir", rid, ct),
        "mkdir-site" => f.Helpers.MkdirAsync(c ?? f.Caller, "site:Box", "newdir", rid, ct),
        "rename" => f.Helpers.RenameAsync(c ?? f.Caller, "local:Work", "a.txt", "b.txt", rid, ct),
        "delete" => f.Helpers.DeleteAsync(c ?? f.Caller, "local:Work", "a.txt", rid, ct),
        _ => throw new ArgumentException(tool),
    };

    public static TheoryData<string, string> ToolsTimesAnswers()
    {
        var d = new TheoryData<string, string>();
        foreach (var t in new[] { "upload", "download", "mkdir-local", "mkdir-site", "rename", "delete" })
        foreach (var a in new[] { "deny", "timeout", "cancel" })
            d.Add(t, a);
        return d;
    }

    [Theory]
    [MemberData(nameof(ToolsTimesAnswers))]
    public async Task No_write_happens_without_allow(string tool, string answer)
    {
        await using var f = Setup();
        using var cts = new CancellationTokenSource();
        f.Approver.Write = answer switch
        {
            "deny" => (_, _) => Task.FromResult(AiDecision.Deny),
            "timeout" => (_, _) => Task.FromResult(AiDecision.TimedOut),
            _ => async (_, ct) => { await cts.CancelAsync(); await Task.Delay(Timeout.Infinite, ct); return AiDecision.Allow; },
        };
        var call = Call(f, tool, ct: cts.Token);
        if (answer == "cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        else
        {
            var e = await Assert.ThrowsAsync<AiRefusedException>(() => call);
            Assert.Equal(answer == "deny" ? AiText.Denied : AiText.Timeout, e.Message);
        }
        await IdleAsync(f);
        Assert.Single(f.Approver.Asked);
        Assert.Equal("A", File.ReadAllText(Path.Combine(f.Work, "a.txt")));
        foreach (var gone in new[] { "b.txt", "r.bin", "newdir" }) Assert.False(Path.Exists(Path.Combine(f.Work, gone)), gone);
        Assert.False(f.Remote.Files.ContainsKey("/data/ferry/a.txt"));
        Assert.False(f.Remote.Dirs.ContainsKey("/data/ferry/newdir"));
        Assert.All(f.Conns.Queues.SelectMany(q => q.Queue.Snapshot()), i => Assert.NotEqual(TransferState.Completed, i.State));
        foreach (var key in new[]
                 {
                     DestinationKey.Remote(f.Box.Id, "/data/ferry/a.txt"), DestinationKey.Remote(f.Box.Id, "/data/ferry/newdir"),
                     DestinationKey.Local(Path.Combine(f.Work, "r.bin")), DestinationKey.Local(Path.Combine(f.Work, "newdir")),
                     DestinationKey.Local(Path.Combine(f.Work, "a.txt")), DestinationKey.Local(Path.Combine(f.Work, "b.txt")),
                 })
            Assert.Null(f.Locks.HolderOf(key));
        var word = answer switch { "deny" => "-> denied", "timeout" => "-> timeout", _ => "-> cancelled" };
        Assert.Contains(f.AuditLines, l => l.Contains(word));
    }

    [Fact]
    public async Task Allow_queues_exactly_the_listed_folder_set()
    {
        await using var f = Setup();
        var game = Path.Combine(f.Work, "game");
        Directory.CreateDirectory(Path.Combine(game, "dlc"));
        File.WriteAllText(Path.Combine(game, "1.bin"), "1");
        File.WriteAllText(Path.Combine(game, "dlc", "2.bin"), "22");
        f.Approver.Write = (r, _) =>
        {
            File.WriteAllText(Path.Combine(game, "3.bin"), "added while the popup was open");
            return Task.FromResult(AiDecision.Allow);
        };
        var result = await f.Helpers.QueueUploadAsync(f.Caller, "local:Work", "game", "site:Box", "/up", null, Ct);
        Assert.Equal("queued", result.Outcome);
        Assert.Equal(2, result.TransferIds.Count);
        var asked = Assert.Single(f.Approver.Asked);
        Assert.Equal(2, asked.Files);
        Assert.Equal(3, asked.Bytes);
        Assert.Equal("upload", asked.Action);
        Assert.Equal("local:Work /game", asked.Source);
        Assert.Equal("site:Box /up/game", asked.Destination);
        await IdleAsync(f);
        Assert.Equal("1"u8.ToArray(), f.Remote.Files["/data/ferry/up/game/1.bin"]);
        Assert.Equal("22"u8.ToArray(), f.Remote.Files["/data/ferry/up/game/dlc/2.bin"]);
        Assert.False(f.Remote.Files.ContainsKey("/data/ferry/up/game/3.bin"));
        Assert.All(f.Conns.Queues.SelectMany(q => q.Queue.Snapshot()), i => Assert.Equal("claude.exe", i.AskedBy));
    }

    [Fact]
    public async Task Left_out_and_already_exist_counts_reach_the_popup()
    {
        await using var f = Setup();
        using var outside = new TempDir();
        var game = Path.Combine(f.Work, "game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "1.bin"), "1");
        File.WriteAllText(Path.Combine(game, "2.bin"), "2");
        Assert.True(TestLinks.CreateDirectoryLink(Path.Combine(game, "link"), outside.Path));
        f.Remote.Dirs["/data/ferry/game"] = true;
        f.Remote.Files["/data/ferry/game/1.bin"] = [9];
        await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.QueueUploadAsync(f.Caller, "local:Work", "game", "site:Box", "/", null, Ct));
        var asked = Assert.Single(f.Approver.Asked);
        Assert.Equal(1, asked.LeftOut);
        Assert.Equal(1, asked.AlreadyExist);
        Assert.Equal(2, asked.Files);
    }

    [Fact]
    public async Task Read_only_folder_refuses_before_any_popup()
    {
        await using var f = Setup();
        using var docs = new TempDir();
        File.WriteAllText(docs.Combine("keep.txt"), "k");
        f.Folders.Add(new AiFolder("Docs", docs.Path));
        foreach (var call in new Func<Task>[]
                 {
                     () => f.Helpers.QueueDownloadAsync(f.Caller, "site:Box", "r.bin", "local:Docs", "/", null, Ct),
                     () => f.Helpers.MkdirAsync(f.Caller, "local:Docs", "x", null, Ct),
                     () => f.Helpers.RenameAsync(f.Caller, "local:Docs", "keep.txt", "k2.txt", null, Ct),
                     () => f.Helpers.DeleteAsync(f.Caller, "local:Docs", "keep.txt", null, Ct),
                 })
            Assert.Equal(AiText.ReadOnly, (await Assert.ThrowsAsync<AiRefusedException>(call)).Message);
        Assert.Empty(f.Approver.Asked);
        Assert.Equal(0, f.Connections);
        Assert.True(File.Exists(docs.Combine("keep.txt")));
    }

    [Fact]
    public async Task A_second_write_while_a_popup_is_open_is_refused_one_at_a_time()
    {
        await using var f = Setup();
        var popup = Hold(f);
        var first = f.Helpers.MkdirAsync(f.Caller, "local:Work", "x", null, Ct);
        await WaitUntilAsync(() => f.Approver.Asked.Count == 1);
        var e = await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.MkdirAsync(f.Caller, "local:Work", "y", null, Ct));
        Assert.Equal(AiText.OneAtATime, e.Message);
        Assert.Null(f.Locks.HolderOf(DestinationKey.Local(Path.Combine(f.Work, "y"))));
        Assert.NotNull(f.Locks.HolderOf(DestinationKey.Local(Path.Combine(f.Work, "x"))));
        popup.SetResult(AiDecision.Allow);
        Assert.Equal("done", (await first).Outcome);
        Assert.True(Directory.Exists(Path.Combine(f.Work, "x")));
        Assert.Null(f.Locks.HolderOf(DestinationKey.Local(Path.Combine(f.Work, "x"))));
        Assert.Equal("done", (await f.Helpers.MkdirAsync(f.Caller, "local:Work", "y", null, Ct)).Outcome); // free again
    }

    [Fact]
    public async Task Two_clients_same_target_one_popup_other_busy()
    {
        await using var f = Setup();
        var popup = Hold(f);
        var gemini = new AiCaller(new AiClientIdentity(new string('9', 64), "gemini.exe", @"C:\g\gemini.exe", null, null, false));
        var first = f.Helpers.MkdirAsync(f.Caller, "local:Work", "x", null, Ct);
        await WaitUntilAsync(() => f.Approver.Asked.Count == 1);
        var e = await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.MkdirAsync(gemini, "local:Work", "x", null, Ct));
        Assert.Equal(AiText.Busy("local:Work /x"), e.Message);
        Assert.Single(f.Approver.Asked);
        popup.SetResult(AiDecision.Deny);
        await Assert.ThrowsAsync<AiRefusedException>(() => first);
    }

    [Fact]
    public async Task Ai_write_to_a_target_the_owners_queue_is_writing_is_busy()
    {
        await using var f = Setup();
        f.Remote.Gate = new SemaphoreSlim(0);
        f.Remote.Files["/data/ferry/r.bin"] = new byte[100_000];
        await using var owner = new TransferQueue(f.Remote.Connect, 1, ConflictAction.Ask, f.Time, locks: f.Locks,
            keyOf: i => i.Direction == TransferDirection.Upload ? DestinationKey.Remote(f.Box.Id, i.RemotePath) : DestinationKey.Local(i.LocalPath),
            owner: new DestinationHolder("you", () => { }));
        var mine = owner.EnqueueDownload("/data/ferry/r.bin", Path.Combine(f.Work, "r.bin"));
        await WaitUntilAsync(() => f.Locks.HolderOf(DestinationKey.Local(Path.Combine(f.Work, "r.bin"))) != null);
        var e = await Assert.ThrowsAsync<AiRefusedException>(() => Call(f, "download"));
        Assert.Equal(AiText.Busy("local:Work /r.bin"), e.Message);
        Assert.Empty(f.Approver.Asked);
        f.Remote.Gate.Release(1000);
        await owner.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, mine.State);
    }

    [Fact]
    public async Task Renaming_a_folder_with_a_file_being_written_inside_is_busy()
    {
        await using var f = Setup();
        using var l = f.Locks.TryTake(DestinationKey.Local(Path.Combine(f.Work, "sub", "x.bin")), new DestinationHolder("you", () => { }));
        var e = await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.RenameAsync(f.Caller, "local:Work", "sub", "sub2", null, Ct));
        Assert.StartsWith("busy: ", e.Message);
        Assert.Empty(f.Approver.Asked);
    }

    [Fact]
    public async Task Same_request_id_twice_queues_once()
    {
        await using var f = Setup();
        Allow(f);
        var a = await Call(f, "upload", rid: "r1");
        await IdleAsync(f);
        var b = await Call(f, "upload", rid: "r1");
        Assert.Same(a, b);
        Assert.Single(f.Approver.Asked);
        Assert.Single(f.Conns.Queues.SelectMany(q => q.Queue.Snapshot()));
        Assert.Contains(f.AuditLines, l => l.Contains("-> repeat"));
    }

    [Fact]
    public async Task Denied_request_id_repeats_denied()
    {
        await using var f = Setup();
        await Assert.ThrowsAsync<AiRefusedException>(() => Call(f, "mkdir-local", rid: "r2"));
        var e = await Assert.ThrowsAsync<AiRefusedException>(() => Call(f, "mkdir-local", rid: "r2"));
        Assert.Equal(AiText.Denied, e.Message);
        Assert.Single(f.Approver.Asked);
    }

    [Fact]
    public async Task Repeat_while_popup_open_is_pending_and_still_one_popup()
    {
        await using var f = Setup();
        var popup = Hold(f);
        var first = Call(f, "upload", rid: "r3");
        await WaitUntilAsync(() => f.Approver.Asked.Count == 1);
        var again = await Call(f, "upload", rid: "r3");
        Assert.Equal("pending", again.Outcome);
        Assert.Single(f.Approver.Asked);
        popup.SetResult(AiDecision.Allow);
        var result = await first;
        Assert.Equal("queued", result.Outcome);
        Assert.Same(result, await Call(f, "upload", rid: "r3"));
        Assert.Single(f.Approver.Asked);
    }

    [Fact]
    public async Task Request_ids_expire_after_10_minutes()
    {
        await using var f = Setup();
        await Assert.ThrowsAsync<AiRefusedException>(() => Call(f, "mkdir-local", rid: "r4"));
        f.Time.Advance(AiIdempotency.Window);
        await Assert.ThrowsAsync<AiRefusedException>(() => Call(f, "mkdir-local", rid: "r4"));
        Assert.Equal(2, f.Approver.Asked.Count);
    }

    [Fact]
    public async Task Download_into_staging_carries_the_push_note()
    {
        await using var f = Setup();
        var staging = Path.Combine(f.Work, "staging");
        Directory.CreateDirectory(staging);
        f.Sites.Add(new Site(Guid.NewGuid(), "PS5", new Remote.ConnectionProfile("10.0.0.5", 2121, Remote.Protocol.Ftp, "anon"), null, null, null)
            { Kind = SiteKind.PS5, StagingFolder = staging });
        await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.QueueDownloadAsync(f.Caller, "site:Box", "r.bin", "local:Work", "staging", null, Ct));
        Assert.Equal("this is the staging folder of PS5 'PS5': files will then be pushed to the PS5", Assert.Single(f.Approver.Asked).StagingNote);
        await Assert.ThrowsAsync<AiRefusedException>(() => Call(f, "download"));
        Assert.Null(f.Approver.Asked[1].StagingNote);
    }

    [Theory]
    [InlineData("ps5", "ps5")]          // the folder lands AS the staging folder (to = the folder above it)
    [InlineData("ps5", "pkgs/ps5")]     // the folder lands around it: its subfolder is the staging folder
    public async Task Download_whose_files_land_in_staging_carries_the_push_note(string remoteFolder, string stagingUnderWork)
    {
        await using var f = Setup();
        var staging = Path.Combine([f.Work, .. stagingUnderWork.Split('/')]);
        Directory.CreateDirectory(staging);
        f.Sites.Add(new Site(Guid.NewGuid(), "PS5", new Remote.ConnectionProfile("10.0.0.5", 2121, Remote.Protocol.Ftp, "anon"), null, null, null)
            { Kind = SiteKind.PS5, StagingFolder = staging });
        var name = stagingUnderWork.Split('/')[0];
        f.Remote.Dirs["/data/ferry/" + name] = true;
        f.Remote.Files[$"/data/ferry/{stagingUnderWork}/game.pkg"] = [1, 2, 3];
        if (name != remoteFolder) f.Remote.Dirs["/data/ferry/" + stagingUnderWork] = true;
        await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.QueueDownloadAsync(f.Caller, "site:Box", name, "local:Work", "/", null, Ct));
        Assert.Equal("this is the staging folder of PS5 'PS5': files will then be pushed to the PS5", Assert.Single(f.Approver.Asked).StagingNote);
    }

    [Fact]
    public async Task A_staging_folder_named_through_a_junction_still_carries_the_note()
    {
        await using var f = Setup();
        Directory.CreateDirectory(Path.Combine(f.Work, "ps5"));
        var alias = Path.Combine(f.Dir.Path, "staging-alias");
        Assert.True(TestLinks.CreateDirectoryLink(alias, Path.Combine(f.Work, "ps5")), "could not create a junction");
        f.Sites.Add(new Site(Guid.NewGuid(), "PS5", new Remote.ConnectionProfile("10.0.0.5", 2121, Remote.Protocol.Ftp, "anon"), null, null, null)
            { Kind = SiteKind.PS5, StagingFolder = alias });
        f.Remote.Dirs["/data/ferry/ps5"] = true;
        f.Remote.Files["/data/ferry/ps5/game.pkg"] = [1, 2, 3];
        await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.QueueDownloadAsync(f.Caller, "site:Box", "ps5", "local:Work", "/", null, Ct));
        Assert.NotNull(Assert.Single(f.Approver.Asked).StagingNote);
    }

    [Fact]
    public async Task Delete_refuses_a_non_empty_folder()
    {
        await using var f = Setup();
        File.WriteAllText(Path.Combine(f.Work, "sub", "x.txt"), "x");
        Assert.Equal(AiText.NotEmpty, (await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.DeleteAsync(f.Caller, "local:Work", "sub", null, Ct))).Message);
        f.Remote.Dirs["/data/ferry/d"] = true;
        f.Remote.Files["/data/ferry/d/x"] = [1];
        Assert.Equal(AiText.NotEmpty, (await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.DeleteAsync(f.Caller, "site:Box", "d", null, Ct))).Message);
        Assert.Empty(f.Approver.Asked);
        Allow(f);
        File.Delete(Path.Combine(f.Work, "sub", "x.txt"));
        Assert.Equal("done", (await f.Helpers.DeleteAsync(f.Caller, "local:Work", "sub", null, Ct)).Outcome);
        Assert.False(Directory.Exists(Path.Combine(f.Work, "sub")));
        Assert.Equal("done", (await f.Helpers.DeleteAsync(f.Caller, "site:Box", "r.bin", null, Ct)).Outcome);
        Assert.False(f.Remote.Files.ContainsKey("/data/ferry/r.bin"));
    }

    [Fact]
    public async Task Rename_refuses_an_existing_target()
    {
        await using var f = Setup();
        File.WriteAllText(Path.Combine(f.Work, "b.txt"), "B");
        Assert.Equal(AiText.Exists, (await Assert.ThrowsAsync<AiRefusedException>(() => Call(f, "rename"))).Message);
        Assert.Empty(f.Approver.Asked);
        Allow(f);
        File.Delete(Path.Combine(f.Work, "b.txt"));
        Assert.Equal("done", (await Call(f, "rename")).Outcome);
        Assert.Equal("A", File.ReadAllText(Path.Combine(f.Work, "b.txt")));
        Assert.Equal("done", (await f.Helpers.RenameAsync(f.Caller, "site:Box", "r.bin", "s.bin", null, Ct)).Outcome);
        Assert.True(f.Remote.Files.ContainsKey("/data/ferry/s.bin"));
    }

    [Fact]
    public async Task Mkdir_on_an_ai_site_stays_inside_its_remote_folder()
    {
        await using var f = Setup();
        Allow(f);
        await f.Helpers.MkdirAsync(f.Caller, "site:Box", "/a/b/", null, Ct);
        Assert.True(f.Remote.Dirs.ContainsKey("/data/ferry/a/b"));
        Assert.False(f.Remote.Dirs.ContainsKey("/a"));
        Assert.Equal("site:Box /a/b", f.Approver.Asked.Single().Source);
    }

    [Fact]
    public async Task Popup_text_is_escaped()
    {
        await using var f = Setup();
        // An AI can't send such a name (AiPaths refuses it), but the owner's own folder names reach the popup too.
        using var odd = new TempDir();
        File.WriteAllText(odd.Combine("a.txt"), "a");
        f.Folders.Add(new AiFolder("Wo\u202Erk", odd.Path, ReadOnly: false));
        await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.QueueUploadAsync(f.Caller, "local:Wo\u202Erk", "a.txt", "site:Box", "/", null, Ct));
        var asked = Assert.Single(f.Approver.Asked);
        Assert.Contains("\\u{202E}", asked.Source);
        Assert.DoesNotContain('\u202E', asked.Source);
    }

    [Fact]
    public async Task Folder_removed_from_settings_fails_queued_items_at_open()
    {
        await using var f = Setup();
        Allow(f);
        f.Remote.Gate = new SemaphoreSlim(0);
        f.Remote.Dirs["/data/ferry/set"] = true;
        f.Remote.Files["/data/ferry/set/1.bin"] = new byte[100_000];
        f.Remote.Files["/data/ferry/set/2.bin"] = new byte[100_000];
        var result = await f.Helpers.QueueDownloadAsync(f.Caller, "site:Box", "set", "local:Work", "/", null, Ct);
        Assert.Equal(2, result.TransferIds.Count);
        await WaitUntilAsync(() => !f.Remote.ReadOffsets.IsEmpty);
        f.Folders.Clear(); // the owner removed the AI folder in Settings
        f.Remote.Gate.Release(10_000);
        await IdleAsync(f);
        var items = f.Conns.Queues.SelectMany(q => q.Queue.Snapshot()).ToList();
        Assert.All(items, i => Assert.Equal(TransferState.Failed, i.State));
        Assert.False(File.Exists(Path.Combine(f.Work, "set", "1.bin")));
        Assert.False(File.Exists(Path.Combine(f.Work, "set", "2.bin")));
    }

    [Fact]
    public async Task Local_ai_writes_go_to_the_write_log()
    {
        await using var f = Setup();
        Allow(f);
        await f.Helpers.MkdirAsync(f.Caller, "local:Work", "m", null, Ct);
        await Call(f, "download");
        await IdleAsync(f);
        await f.Helpers.DeleteAsync(f.Caller, "local:Work", "m", null, Ct);
        await f.Helpers.RenameAsync(f.Caller, "local:Work", "a.txt", "b.txt", null, Ct);
        await f.Helpers.MkdirAsync(f.Caller, "site:Box", "remote-only", null, Ct);
        var lines = File.ReadAllLines(f.WriteLog.Path).Select(l => l.Split('\t')).ToList();
        Assert.All(lines, l => Assert.Equal("AI:claude.exe", l[1]));
        Assert.All(lines, l => Assert.Equal("127.0.0.1", l[2]));
        Assert.Equal(["MKD /Work/m", "STOR /Work/r.bin", "RMD /Work/m", "RNTO /Work/a.txt /Work/b.txt"],
            lines.Select(l => string.Join(' ', l[3..])).ToArray());
    }
}
