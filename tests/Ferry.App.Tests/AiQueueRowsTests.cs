using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Ai;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests;

public class AiQueueRowsTests
{
    private static async Task FireUntilAsync(ManualTicker ticker, Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            ticker.Fire();
            await Task.Delay(20);
        }
        ticker.Fire();
    }

    /// <summary>An AI site on a loopback server holding a.bin and b.bin, and a writable AI folder that already has both.</summary>
    private static async Task<(LocalServer Server, Site Site, string Folder)> SetUpAsync(AiWorld w)
    {
        var server = await LocalServer.StartAsync();
        File.WriteAllBytes(server.Root.Combine("a.bin"), new byte[3000]);
        File.WriteAllBytes(server.Root.Combine("b.bin"), new byte[3000]);
        var folder = Directory.CreateDirectory(w.Dir.Combine("Work")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.bin"), "old");
        File.WriteAllText(Path.Combine(folder, "b.bin"), "old");
        w.Settings.Ai.Folders = [new AiFolder("Work", folder, ReadOnly: false)];
        var site = w.Sites.Save("Box", server.Profile());
        w.Sites.UpdateAi(site.Id, true, "/");
        return (server, w.Sites.Sites.Single(), folder);
    }

    [Fact]
    public async Task Ai_row_overwrite_affects_only_that_row()
    {
        using var w = new AiWorld();
        var (server, site, folder) = await SetUpAsync(w);
        await using var _ = server;
        var ticker = new ManualTicker();
        var vm = new QueueViewModel(ticker, w.Dialogs);
        vm.AttachAi(w.Ai.Connections, w.Locks);
        var q = w.Ai.Connections.QueueFor(site);
        q.EnqueueDownload("/a.bin", Path.Combine(folder, "a.bin"), i => i.AskedBy = "claude.exe");
        q.EnqueueDownload("/b.bin", Path.Combine(folder, "b.bin"), i => i.AskedBy = "claude.exe");

        TransferRowViewModel? Row(string name) => vm.Rows.FirstOrDefault(r => r.Name == name);
        await FireUntilAsync(ticker, () => Row("a.bin") is { IsPushDecision: true } && Row("b.bin") is { IsPushDecision: true });
        Assert.Equal("AI: claude.exe → Box", Row("a.bin")!.Source);

        vm.OverwriteCommand.Execute(Row("a.bin"));
        await FireUntilAsync(ticker, () => Row("a.bin")!.State == TransferState.Completed);
        Assert.Equal(TransferState.NeedsDecision, Row("b.bin")!.State);
        Assert.Equal(3000, new FileInfo(Path.Combine(folder, "a.bin")).Length);
        Assert.Equal("old", File.ReadAllText(Path.Combine(folder, "b.bin")));

        vm.SkipCommand.Execute(Row("b.bin"));
        await FireUntilAsync(ticker, () => Row("b.bin")!.State == TransferState.Skipped);
        Assert.Empty(w.Dialogs.Conflicts);
    }

    [Fact]
    public async Task Ai_rows_never_open_the_conflict_dialog()
    {
        using var w = new AiWorld();
        var (server, site, folder) = await SetUpAsync(w);
        await using var _ = server;
        var ticker = new ManualTicker();
        var vm = new QueueViewModel(ticker, w.Dialogs);
        vm.AttachAi(w.Ai.Connections, w.Locks);
        await using var owner = new TransferQueue(() => Ferry.Core.Remote.RemoteFactory.Create(server.Profile(), NeverTrust.Instance), 1);
        vm.Attach(owner); // the owner's queue is attached too: its conflicts would use the dialog
        w.Ai.Connections.QueueFor(site).EnqueueDownload("/a.bin", Path.Combine(folder, "a.bin"), i => i.AskedBy = "claude.exe");
        await FireUntilAsync(ticker, () => vm.Rows.Any(r => r.IsPushDecision));
        for (var i = 0; i < 5; i++) { ticker.Fire(); await Task.Delay(20, TestContext.Current.CancellationToken); }
        Assert.Empty(w.Dialogs.Conflicts);
        Assert.Contains("waiting for you", vm.Summary);
    }

    [Fact]
    public async Task Owner_row_waiting_shows_the_ai_label_and_cancel_ai_works()
    {
        using var w = new AiWorld();
        var (server, site, folder) = await SetUpAsync(w);
        await using var _ = server;
        var target = Path.Combine(folder, "fresh.bin");
        DestinationLock? held = null;
        var cancelled = 0;
        held = w.Locks.TryTake(DestinationKey.Local(target), new DestinationHolder("Claude", () =>
        {
            cancelled++;
            held!.Dispose(); // what cancelling the AI's item does: it settles and lets go
        }));
        Assert.NotNull(held);

        var ticker = new ManualTicker();
        var browse = new BrowseViewModel(w.Sites, w.Dialogs, ticker, () => w.Settings, w.Leases, locks: w.Locks);
        await browse.ConnectSiteAsync(site);
        Assert.True(browse.Connection.IsConnected);
        browse.Connection.Queue!.EnqueueDownload("/a.bin", target);
        TransferRowViewModel? Row() => browse.Queue.Rows.FirstOrDefault();
        await FireUntilAsync(ticker, () => Row() is { WaitingFor: not null });
        Assert.Equal("waiting: Claude is writing this", Row()!.StateText);
        Assert.True(Row()!.CanCancelAi);

        browse.Queue.CancelAiTransferCommand.Execute(Row());
        Assert.Equal(1, cancelled);
        await FireUntilAsync(ticker, () => Row()!.State == TransferState.Completed);
        Assert.Null(Row()!.WaitingFor);
        Assert.False(Row()!.CanCancelAi);
        Assert.Equal(3000, new FileInfo(target).Length);
    }
}
