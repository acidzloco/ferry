using System.Diagnostics;
using Ferry.Core.Ai;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;
using ModelContextProtocol.Protocol;

namespace Ferry.Core.Tests.Ai;

public class AiHelpersHostTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const int Claude = 10, ClaudeElsewhere = 11, Gemini = 12;

    private static async Task WaitUntilAsync(Func<bool> cond, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(5); }
    }

    private sealed class HostFixture : IAsyncDisposable
    {
        public AiHelpersFixture F { get; } = new();
        public FakeProcessTable Processes { get; } = new FakeProcessTable()
            .Add(Claude, @"C:\Tools\claude.exe").Add(ClaudeElsewhere, @"D:\Other\claude.exe").Add(Gemini, @"C:\g\gemini.exe");
        public AiClientStore Clients { get; }
        public AiHelpersHost Host { get; }
        public int Prompts;

        public HostFixture()
        {
            Clients = new AiClientStore(F.Dir.Combine("ai-clients.json"), F.Time);
            F.Approver.Client = (_, _) => { Interlocked.Increment(ref Prompts); return Task.FromResult(AiDecision.Allow); };
            Host = new AiHelpersHost(F.Helpers, new AiClientResolver(Processes, @"C:\Apps\Ferry\ferry-mcp.exe"), Clients, F.Approver,
                new AiAudit(l => { lock (F.AuditLines) F.AuditLines.Add(l); }, F.Time), F.Conns, F.Time);
        }

        public Task<McpTestSession> ConnectAsync(int pid, string? version = null) =>
            McpTestClient.ConnectToAsync((i, o) => Host.ServeAsync(i, o, pid, Ct), version);

        public McpTestPipe Start(int pid, out Task run) => McpTestClient.Start((i, o) => Host.ServeAsync(i, o, pid, Ct), out run);

        public async ValueTask DisposeAsync()
        {
            await Host.StopAllAsync();
            await F.DisposeAsync();
        }
    }

    private static async Task<HostFixture> OnAsync()
    {
        var h = new HostFixture();
        await h.Host.SetEnabledAsync(true);
        return h;
    }

    /// <summary>The server ends the session without a client handshake (a handshake against a pipe that is already
    /// closed can wait out the client's 60 s init timeout, a client-side race that doesn't matter in real use: the shim
    /// exits and the AI sees that).</summary>
    private static async Task ClosedAtOnceAsync(HostFixture h, int pid)
    {
        h.Start(pid, out var run);
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static Dictionary<string, object?> Args(params (string K, object? V)[] kv) => kv.ToDictionary(p => p.K, p => p.V);

    private static string Text(CallToolResult r) => Assert.IsType<TextContentBlock>(Assert.Single(r.Content)).Text;

    [Fact]
    public async Task First_connect_asks_once_then_remembers()
    {
        await using var h = await OnAsync();
        await using (var s = await h.ConnectAsync(Claude))
        {
            Assert.NotEmpty(await s.Client.ListToolsAsync(cancellationToken: Ct));
            Assert.Single(h.Host.Connected);
            Assert.Equal("claude.exe", h.Host.Connected[0].Label);
        }
        await using (var again = await h.ConnectAsync(Claude))
            Assert.NotEmpty(await again.Client.ListToolsAsync(cancellationToken: Ct));
        Assert.Equal(1, h.Prompts);
        Assert.Single(h.Clients.All);
        await WaitUntilAsync(() => h.Host.Connected.Count == 0);
    }

    [Fact]
    public async Task Denied_first_connect_closes_the_session()
    {
        await using var h = await OnAsync();
        h.F.Approver.Client = (_, _) => Task.FromResult(AiDecision.Deny);
        await ClosedAtOnceAsync(h, Claude);
        Assert.Empty(h.Clients.All);
        Assert.Empty(h.Host.Connected);
        Assert.Contains(h.F.AuditLines, l => l.Contains("deny claude.exe"));
    }

    [Fact]
    public async Task Second_first_connect_prompt_within_a_minute_is_not_shown()
    {
        await using var h = await OnAsync();
        var prompts = 0;
        h.F.Approver.Client = (_, _) => { prompts++; return Task.FromResult(AiDecision.Deny); };
        await ClosedAtOnceAsync(h, Claude);
        h.F.Time.Advance(TimeSpan.FromSeconds(59));
        await ClosedAtOnceAsync(h, Claude);
        Assert.Equal(1, prompts);
        h.F.Time.Advance(TimeSpan.FromSeconds(1));
        await ClosedAtOnceAsync(h, Claude);
        Assert.Equal(2, prompts);
    }

    [Fact]
    public async Task A_second_connect_while_the_first_prompt_is_open_closes_at_once()
    {
        await using var h = await OnAsync();
        var open = new TaskCompletionSource<AiDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompts = 0;
        h.F.Approver.Client = (_, ct) => { prompts++; return open.Task.WaitAsync(ct); };
        var first = h.Start(Claude, out var firstRun);
        await WaitUntilAsync(() => prompts == 1);
        h.Start(Claude, out var secondRun);
        await secondRun.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, prompts);
        open.SetResult(AiDecision.Allow);
        await using var s = await first.ConnectAsync();
        Assert.NotEmpty(await s.Client.ListToolsAsync(cancellationToken: Ct));
    }

    [Fact]
    public async Task Path_change_is_a_new_prompt()
    {
        await using var h = await OnAsync();
        await using (await h.ConnectAsync(Claude)) { }
        await using (await h.ConnectAsync(ClaudeElsewhere)) { }
        Assert.Equal(2, h.Prompts);
        Assert.Equal(2, h.Clients.All.Count);
    }

    [Fact]
    public async Task Forget_ends_the_session_and_asks_again()
    {
        await using var h = await OnAsync();
        var s = await h.ConnectAsync(Claude);
        var key = Assert.Single(h.Clients.All).Key;
        await h.Host.ForgetAsync(key);
        await s.ServerRun.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(h.Clients.All);
        await s.CloseClientAsync();
        await using (await h.ConnectAsync(Claude)) { }
        Assert.Equal(2, h.Prompts);
        Assert.Contains(h.F.AuditLines, l => l.Contains("forget claude.exe"));
    }

    [Fact]
    public async Task Kill_switch_denies_open_popup_cancels_ai_transfers_and_ends_sessions()
    {
        await using var h = await OnAsync();
        h.F.Remote.Gate = new SemaphoreSlim(0);
        h.F.Remote.Files["/data/ferry/big.bin"] = new byte[200_000];
        h.F.Approver.Write = (_, _) => Task.FromResult(AiDecision.Allow);
        await using var s = await h.ConnectAsync(Claude);
        var queued = await s.Client.CallToolAsync("queue_download",
            Args(("from_location", "site:Box"), ("from_path", "big.bin"), ("to_location", "local:Work"), ("to_path", "/")), cancellationToken: Ct);
        Assert.False(queued.IsError == true, Text(queued));
        var item = h.F.Conns.Queues.Single().Queue.Snapshot().Single();
        await WaitUntilAsync(() => item.State == TransferState.Running && !h.F.Remote.ReadOffsets.IsEmpty);

        var popupCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.F.Approver.Write = async (_, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { popupCancelled.TrySetResult(); throw; }
            return AiDecision.Allow;
        };
        var mkdir = s.Client.CallToolAsync("mkdir", Args(("location", "local:Work"), ("path", "x")), cancellationToken: Ct);
        await WaitUntilAsync(() => h.F.Approver.Asked.Count == 2);

        await h.Host.StopAllAsync();
        await popupCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await s.ServerRun.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(h.Host.Enabled);
        Assert.Equal(TransferState.Cancelled, item.State);
        Assert.False(Directory.Exists(Path.Combine(h.F.Work, "x")));
        Assert.Null(h.F.Locks.HolderOf(DestinationKey.Local(Path.Combine(h.F.Work, "x"))));
        Assert.Contains(h.F.AuditLines, l => l.EndsWith(" kill switch", StringComparison.Ordinal));
        h.F.Remote.Gate.Release(1000);

        // Off: a new connection is closed at once, without a prompt.
        await ClosedAtOnceAsync(h, Gemini);
        Assert.Equal(1, h.Prompts);
        _ = mkdir;
    }

    [Fact]
    public async Task Client_disconnect_during_popup_closes_it_and_frees_the_lock()
    {
        await using var h = await OnAsync();
        var popupCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.F.Approver.Write = async (_, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { popupCancelled.TrySetResult(); throw; }
            return AiDecision.Allow;
        };
        var s = await h.ConnectAsync(Claude);
        _ = s.Client.CallToolAsync("mkdir", Args(("location", "local:Work"), ("path", "x")), cancellationToken: Ct);
        await WaitUntilAsync(() => h.F.Approver.Asked.Count == 1);
        Assert.NotNull(h.F.Locks.HolderOf(DestinationKey.Local(Path.Combine(h.F.Work, "x"))));
        await s.CloseClientAsync();
        await popupCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await s.ServerRun.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => h.F.Locks.HolderOf(DestinationKey.Local(Path.Combine(h.F.Work, "x"))) == null);
        Assert.False(Directory.Exists(Path.Combine(h.F.Work, "x")));
        Assert.Empty(h.Host.Connected);
    }

    [Fact]
    public async Task Turning_off_cancels_an_ai_item_waiting_on_overwrite_and_frees_its_target()
    {
        await using var h = await OnAsync();
        File.WriteAllText(Path.Combine(h.F.Work, "r.bin"), "mine");
        h.F.Remote.Files["/data/ferry/r.bin"] = [1, 2, 3];
        h.F.Approver.Write = (_, _) => Task.FromResult(AiDecision.Allow);
        await using var s = await h.ConnectAsync(Claude);
        var r = await s.Client.CallToolAsync("queue_download",
            Args(("from_location", "site:Box"), ("from_path", "r.bin"), ("to_location", "local:Work"), ("to_path", "")), cancellationToken: Ct);
        Assert.False(r.IsError == true, Text(r));
        var item = h.F.Conns.Queues.Single().Queue.Snapshot().Single();
        await WaitUntilAsync(() => item.State == TransferState.NeedsDecision);
        var key = DestinationKey.Local(Path.Combine(h.F.Work, "r.bin"));
        Assert.NotNull(h.F.Locks.HolderOf(key));
        await h.Host.SetEnabledAsync(false);
        Assert.Equal(TransferState.Cancelled, item.State);
        Assert.Null(h.F.Locks.HolderOf(key));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(h.F.Work, "r.bin")));
        Assert.Contains(h.F.AuditLines, l => l.EndsWith(" AI helpers off", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deny_and_disconnect_ends_the_session()
    {
        await using var h = await OnAsync();
        h.F.Approver.Write = (_, _) => Task.FromResult(AiDecision.DenyAndDisconnect);
        await using var s = await h.ConnectAsync(Claude);
        var r = await s.Client.CallToolAsync("mkdir", Args(("location", "local:Work"), ("path", "x")), cancellationToken: Ct);
        Assert.True(r.IsError);
        Assert.Equal(AiText.Denied, Text(r));
        await s.ServerRun.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(h.Host.Connected);
    }

    [Fact]
    public async Task While_off_no_session_starts()
    {
        var h = new HostFixture();
        await using var _ = h;
        Assert.False(h.Host.Enabled);
        await ClosedAtOnceAsync(h, Claude);
        Assert.Equal(0, h.Prompts);
    }
}
