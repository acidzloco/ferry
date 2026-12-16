using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests;

public class QueueViewModelTests
{
    private static TransferQueue NewQueue(LocalServer server, int parallelism = 2) =>
        new(() => RemoteFactory.Create(server.Profile(), NeverTrust.Instance), parallelism);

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

    [Fact]
    public async Task Rows_update_only_on_ticker()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        File.WriteAllBytes(dir.Combine("a.bin"), new byte[1000]);
        var ticker = new ManualTicker();
        var vm = new QueueViewModel(ticker, new FakeDialogs());
        await using var q = NewQueue(server);
        vm.Attach(q);

        q.EnqueueUpload(dir.Combine("a.bin"), "/a.bin");
        await q.WhenIdleAsync(CancellationToken.None);
        Assert.Empty(vm.Rows);

        ticker.Fire();
        var row = Assert.Single(vm.Rows);
        Assert.Equal("a.bin", row.Name);
        Assert.Equal(TransferState.Completed, row.State);
        Assert.Equal(100, row.Percent);
        Assert.Equal("1000 B / 1000 B", row.ProgressText);
        Assert.Equal("Upload", row.DirectionIcon);
    }

    [Fact]
    public void Row_texts_while_running()
    {
        var row = new TransferRowViewModel(Guid.NewGuid());
        row.Apply(TransferDirection.Download, "game.pkg", total: 4L * 1024 * 1024 * 1024, done: 1288490189, bytesPerSecond: 38 * 1024 * 1024,
            eta: new TimeSpan(0, 7, 12), TransferState.Running, error: null);
        Assert.Equal(30, row.Percent, 0);
        Assert.Equal("1.2 GB / 4.0 GB", row.ProgressText);
        Assert.Equal("38.0 MB/s", row.SpeedText);
        Assert.Equal("7:12", row.EtaText);
        Assert.Equal("Download", row.DirectionIcon);

        row.Apply(TransferDirection.Download, "game.pkg", 100, 50, 0, null, TransferState.Paused, null);
        Assert.Equal("", row.SpeedText);
        Assert.Equal("", row.EtaText);
        Assert.Equal("Paused", row.StateText);

        row.Apply(TransferDirection.Download, "game.pkg", 100, 50, 0, null, TransferState.Failed, "Connection refused");
        Assert.Equal("Failed: Connection refused", row.StateText);
    }

    [Fact]
    public async Task Apply_to_all_answers_remaining_conflicts()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var ticker = new ManualTicker();
        var dialogs = new FakeDialogs { ConflictAnswer = (ConflictAction.Overwrite, true) };
        var vm = new QueueViewModel(ticker, dialogs);
        await using var q = NewQueue(server);
        vm.Attach(q);

        var items = Enumerable.Range(0, 5).Select(i =>
        {
            File.WriteAllBytes(dir.Combine($"f{i}.bin"), [1, 2, 3, 4]);
            File.WriteAllBytes(Path.Combine(server.Root.Path, $"f{i}.bin"), [9]);
            return q.EnqueueUpload(dir.Combine($"f{i}.bin"), $"/f{i}.bin");
        }).ToList();

        await FireUntilAsync(ticker, () => items.All(i => i.State == TransferState.Completed));
        Assert.Single(dialogs.Conflicts);
        Assert.All(Enumerable.Range(0, 5), i => Assert.Equal(4, new FileInfo(Path.Combine(server.Root.Path, $"f{i}.bin")).Length));
        Assert.Contains("5 done", vm.Summary);
    }

    [Fact]
    public async Task Closed_dialog_is_not_asked_again_until_retry()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var ticker = new ManualTicker();
        var dialogs = new FakeDialogs { ConflictAnswer = null };
        var vm = new QueueViewModel(ticker, dialogs);
        await using var q = NewQueue(server);
        vm.Attach(q);
        File.WriteAllBytes(dir.Combine("x.bin"), [1, 2]);
        File.WriteAllBytes(Path.Combine(server.Root.Path, "x.bin"), [9]);
        var item = q.EnqueueUpload(dir.Combine("x.bin"), "/x.bin");

        await FireUntilAsync(ticker, () => item.State == TransferState.NeedsDecision);
        for (var i = 0; i < 5; i++) ticker.Fire();
        Assert.Single(dialogs.Conflicts);
        Assert.Equal(TransferState.NeedsDecision, item.State);

        dialogs.ConflictAnswer = (ConflictAction.Skip, false);
        vm.RetryFailedCommand.Execute(null);
        await FireUntilAsync(ticker, () => item.State == TransferState.Skipped);
        Assert.Equal(2, dialogs.Conflicts.Count);
    }

    [Fact]
    public async Task Clear_finished_removes_completed_rows()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        File.WriteAllBytes(dir.Combine("a.bin"), [1]);
        var ticker = new ManualTicker();
        var vm = new QueueViewModel(ticker, new FakeDialogs());
        await using var q = NewQueue(server);
        vm.Attach(q);
        q.EnqueueUpload(dir.Combine("a.bin"), "/a.bin");
        await q.WhenIdleAsync(CancellationToken.None);
        ticker.Fire();
        Assert.Single(vm.Rows);

        vm.ClearFinishedCommand.Execute(null);
        Assert.Empty(vm.Rows);
        ticker.Fire();
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task Detach_clears_rows()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        File.WriteAllBytes(dir.Combine("a.bin"), [1]);
        var ticker = new ManualTicker();
        var vm = new QueueViewModel(ticker, new FakeDialogs());
        await using var q = NewQueue(server);
        vm.Attach(q);
        q.EnqueueUpload(dir.Combine("a.bin"), "/a.bin");
        await q.WhenIdleAsync(CancellationToken.None);
        ticker.Fire();
        vm.Attach(null);
        Assert.Empty(vm.Rows);
        Assert.Equal("No transfers", vm.Summary);
    }

    [Fact]
    public async Task For_all_answer_does_not_carry_over_to_a_later_batch()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var ticker = new ManualTicker();
        var dialogs = new FakeDialogs { ConflictAnswer = (ConflictAction.Overwrite, true) };
        var vm = new QueueViewModel(ticker, dialogs);
        await using var q = NewQueue(server);
        vm.Attach(q);
        TransferItem Up(string n)
        {
            File.WriteAllBytes(dir.Combine(n), [1, 2]);
            File.WriteAllBytes(Path.Combine(server.Root.Path, n), [9]);
            return q.EnqueueUpload(dir.Combine(n), "/" + n);
        }
        var a = new[] { Up("a1"), Up("a2") };
        await FireUntilAsync(ticker, () => a.All(i => i.State == TransferState.Completed));
        Assert.Single(dialogs.Conflicts);

        dialogs.ConflictAnswer = (ConflictAction.Skip, false);
        var later = Up("b1");
        await FireUntilAsync(ticker, () => later.State == TransferState.Skipped);
        Assert.Equal(2, dialogs.Conflicts.Count);
    }

    [Fact]
    public async Task Has_work_while_queued_running_or_waiting_for_a_decision()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var ticker = new ManualTicker();
        var dialogs = new FakeDialogs { ConflictAnswer = null };
        var vm = new QueueViewModel(ticker, dialogs);
        Assert.False(vm.HasWork);
        await using var q = NewQueue(server);
        vm.Attach(q);
        Assert.False(vm.HasWork);
        File.WriteAllBytes(dir.Combine("a"), [1, 2]);
        File.WriteAllBytes(Path.Combine(server.Root.Path, "a"), [9]);
        var item = q.EnqueueUpload(dir.Combine("a"), "/a");
        Assert.True(vm.HasWork);
        await FireUntilAsync(ticker, () => item.State == TransferState.NeedsDecision);
        Assert.True(vm.HasWork); // waiting for the user still counts
        q.Cancel(item.Id);
        Assert.False(vm.HasWork);
    }

    [Fact]
    public async Task Active_count_counts_queued_running_and_waiting()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var ticker = new ManualTicker();
        var vm = new QueueViewModel(ticker, new FakeDialogs { ConflictAnswer = null });
        Assert.Equal(0, vm.ActiveCount);
        await using var q = NewQueue(server);
        vm.Attach(q);
        File.WriteAllBytes(dir.Combine("a"), [1]);
        File.WriteAllBytes(Path.Combine(server.Root.Path, "a"), [9]);
        var item = q.EnqueueUpload(dir.Combine("a"), "/a");
        await FireUntilAsync(ticker, () => item.State == TransferState.NeedsDecision);
        Assert.Equal(1, vm.ActiveCount);
    }
}
