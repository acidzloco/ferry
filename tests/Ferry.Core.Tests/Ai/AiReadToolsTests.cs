using System.Text.Json;
using Ferry.Core.Ai;
using Ferry.Core.Transfer;

namespace Ferry.Core.Tests.Ai;

public class AiReadToolsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task List_sites_has_only_ai_reach_and_no_secrets()
    {
        await using var f = new AiHelpersFixture();
        var places = f.Helpers.ListSites(f.Caller);
        Assert.Equal(["local:Work", "site:Box"], places.Select(p => p.Location).ToArray());
        Assert.Equal("Local", places[0].Kind);
        Assert.Equal("PC", places[1].Kind);
        Assert.False(places[0].ReadOnly);
        var json = JsonSerializer.Serialize(places) + JsonSerializer.Serialize(f.Helpers.ServerStatus(f.Caller));
        foreach (var secret in new[] { "10.9.8.7", "bob", "pw-123", AiHelpersFixture.Fingerprint, f.Share.Path, f.Work, "NotAllowed" })
            Assert.DoesNotContain(secret, json);
        Assert.Equal(0, f.Connections);
    }

    [Theory]
    [InlineData("local:Work", "../x")]
    [InlineData("local:Work", "a/../../b")]
    [InlineData("local:Work", "C:/Windows")]
    [InlineData("local:Work", "C:foo")]
    [InlineData("local:Work", "\\\\server\\share")]
    [InlineData("local:Work", "\\\\?\\C:\\x")]
    [InlineData("local:Work", "a.txt:secret")]
    [InlineData("local:Work", "CON")]
    [InlineData("local:Work", "name. ")]
    [InlineData("site:Box", "../etc")]
    [InlineData("site:Box", "a\\b")]
    [InlineData("site:Box", "a//b")]
    [InlineData("site:NotAllowed", "/")]
    [InlineData("local:Nope", "/")]
    [InlineData("quick:10.0.0.1", "/")]
    [InlineData("Work", "/")]
    public async Task List_dir_refuses_outside_reach(string location, string path)
    {
        await using var f = new AiHelpersFixture();
        var e = await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.ListDirAsync(f.Caller, location, path, Ct));
        Assert.Equal(AiText.OutsideReach, e.Message);
        Assert.Equal(0, f.Connections);
        Assert.Contains(f.AuditLines, l => l.Contains(" list_dir ") && l.EndsWith("-> " + AiText.OutsideReach, StringComparison.Ordinal));
    }

    [Fact]
    public async Task List_dir_caps_at_1000_with_more()
    {
        await using var f = new AiHelpersFixture();
        for (var i = 0; i < 1005; i++) f.Remote.Files[$"/data/ferry/f{i:0000}.bin"] = [1];
        var listing = await f.Helpers.ListDirAsync(f.Caller, "site:Box", "/", Ct);
        Assert.Equal(1000, listing.Entries.Count);
        Assert.True(listing.More);
        for (var i = 0; i < 10; i++) File.WriteAllText(Path.Combine(f.Work, $"l{i}.txt"), "x");
        var local = await f.Helpers.ListDirAsync(f.Caller, "local:Work", "", Ct);
        Assert.Equal(10, local.Entries.Count);
        Assert.False(local.More);
    }

    [Fact]
    public async Task List_dir_of_an_ai_site_is_confined_to_its_remote_folder()
    {
        await using var f = new AiHelpersFixture();
        f.Remote.Files["/top-secret.txt"] = [1];
        f.Remote.Dirs["/data/ferry/x"] = true;
        f.Remote.Files["/data/ferry/x/inside.bin"] = [1, 2, 3];
        var root = await f.Helpers.ListDirAsync(f.Caller, "site:Box", "/", Ct);
        Assert.Equal(["x"], root.Entries.Select(e => e.Name).ToArray());
        Assert.True(root.Entries[0].Folder);
        var x = await f.Helpers.ListDirAsync(f.Caller, "site:Box", "/x/", Ct);
        Assert.Equal(new AiDirEntry("inside.bin", false, 3, null), Assert.Single(x.Entries));
    }

    [Fact]
    public async Task List_dir_hides_links_and_hidden_system_entries_locally()
    {
        await using var f = new AiHelpersFixture();
        File.WriteAllText(Path.Combine(f.Work, "ok.txt"), "o");
        var hidden = Path.Combine(f.Work, "h.sys");
        File.WriteAllText(hidden, "h");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        using var outside = new TestUtil.TempDir();
        Assert.True(TestUtil.TestLinks.CreateDirectoryLink(Path.Combine(f.Work, "link"), outside.Path));
        var listing = await f.Helpers.ListDirAsync(f.Caller, "local:Work", "/", Ct);
        Assert.Equal(["ok.txt"], listing.Entries.Select(e => e.Name).ToArray());
        await Assert.ThrowsAsync<AiRefusedException>(() => f.Helpers.ListDirAsync(f.Caller, "local:Work", "link", Ct));
    }

    [Fact]
    public async Task A_site_that_fails_is_reported_without_server_text()
    {
        await using var f = new AiHelpersFixture();
        f.Factory = () => throw new IOException("530 Login incorrect for bob with pw-123 at 10.9.8.7");
        var e = await Assert.ThrowsAsync<IOException>(() => f.Helpers.ListDirAsync(f.Caller, "site:Box", "/", Ct));
        Assert.Equal("failed: couldn't reach site:Box", e.Message);
        Assert.DoesNotContain(f.AuditLines, l => l.Contains("pw-123") || l.Contains("bob") || l.Contains("10.9.8.7"));
    }

    [Fact]
    public async Task Queue_status_names_ai_items_and_only_counts_the_owners()
    {
        await using var f = new AiHelpersFixture();
        f.Remote.Gate = new SemaphoreSlim(0);
        f.Remote.Files["/data/ferry/a.bin"] = new byte[100];
        var item = f.Conns.QueueFor(f.Box).EnqueueDownload("/data/ferry/a.bin", Path.Combine(f.Work, "a.bin"), i => i.AskedBy = "claude.exe");
        var status = f.Helpers.QueueStatus(f.Caller);
        var info = Assert.Single(status.Ai);
        Assert.Equal(item.Id, info.Id);
        Assert.Equal("claude.exe", info.Client);
        Assert.Equal("a.bin", info.Name);
        Assert.Equal("Download", info.Direction);
        Assert.Equal(3, status.OwnerTransfers);
        f.Remote.Gate.Release(1000);
    }

    [Fact]
    public async Task Queue_status_never_passes_on_a_connection_error_text()
    {
        // "Could not connect to <ip>:<port>", host-key mismatches and server replies carry the host, port or user.
        await using var f = new AiHelpersFixture();
        f.Factory = () => throw new IOException("Could not connect to 10.9.8.7:2121 as bob.");
        var item = f.Conns.QueueFor(f.Box).EnqueueDownload("/data/ferry/a.bin", Path.Combine(f.Work, "a.bin"), i => i.AskedBy = "claude.exe");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (item.Error == null && sw.ElapsedMilliseconds < 10000) await Task.Delay(5, Ct);
        Assert.NotNull(item.Error);
        var info = Assert.Single(f.Helpers.QueueStatus(f.Caller).Ai);
        Assert.Equal("retrying", info.Error);
        f.Conns.QueueFor(f.Box).Cancel(item.Id);
    }

    [Fact]
    public void Ai_facing_errors_are_fixed_texts()
    {
        Assert.Equal(AiText.Changed, AiHelpers.ErrorForAi(TransferState.Failed, new ChangedSinceApprovalException()));
        Assert.Equal(AiText.ReadOnly, AiHelpers.ErrorForAi(TransferState.Failed, new UnauthorizedAccessException(AiText.ReadOnly)));
        Assert.Equal(AiText.OutsideReach, AiHelpers.ErrorForAi(TransferState.Failed, new UnauthorizedAccessException(AiText.OutsideReach)));
        Assert.Equal("failed", AiHelpers.ErrorForAi(TransferState.Failed, new IOException("identity of 10.9.8.7 changed! Expected ab got cd")));
        Assert.Equal("failed", AiHelpers.ErrorForAi(TransferState.Failed, new UnauthorizedAccessException("Access to C:\\Users\\bob\\x is denied.")));
        Assert.Equal("paused", AiHelpers.ErrorForAi(TransferState.Paused, null));
    }

    [Fact]
    public async Task Every_read_call_writes_one_audit_line_without_names()
    {
        await using var f = new AiHelpersFixture();
        File.WriteAllText(Path.Combine(f.Work, "secret-name.txt"), "x");
        f.Helpers.ListSites(f.Caller);
        await f.Helpers.ListDirAsync(f.Caller, "local:Work", "/", Ct);
        f.Helpers.QueueStatus(f.Caller);
        f.Helpers.ServerStatus(f.Caller);
        var calls = f.AuditLines.Where(l => !l.Contains(" client #")).ToList();
        Assert.Equal(4, calls.Count);
        Assert.Contains(" list_sites ", calls[0]);
        Assert.Contains(" list_dir local:Work / -> ok 1 entries", calls[1]);
        Assert.Contains(" queue_status ", calls[2]);
        Assert.Contains(" server_status ", calls[3]);
        Assert.All(f.AuditLines, l => Assert.DoesNotContain("secret-name", l));
        Assert.All(calls, l => Assert.StartsWith("2026-12-17T10:00:00Z claude.exe #aaaaaaaa ", l));
    }
}
