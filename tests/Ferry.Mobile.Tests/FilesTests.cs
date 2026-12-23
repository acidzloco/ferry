using Avalonia.Headless.XUnit;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Services;

namespace Ferry.Mobile.Tests;

public class FilesTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>Phone storage: "Download" (a granted SAF tree) and "DCIM" (another root, in memory).</summary>
    private sealed class Phone
    {
        public FakeSafDocuments Docs { get; } = new();
        public PathMemoryFileSystem Dcim { get; } = new("saf:k2");
        public CompositeFileSystem Fs() => new([
            new FsRoot("saf:k1", "Download", new SafFileSystem("saf:k1", FakeSafDocuments.Tree, Docs, "Download")),
            new FsRoot("saf:k2", "DCIM", Dcim),
        ]);
    }

    private static async Task Until(Func<bool> cond, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!cond() && DateTime.UtcNow < until) await Task.Delay(10, Ct);
        Assert.True(cond());
    }

    private static (FilesViewModel Files, SiteStore Sites, ManualTicker Ticker, string Dir) Make(Phone phone, string? defaultRoot = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ferry-mobile-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var sites = new SiteStore(Path.Combine(dir, "sites.json"), new InMemorySecretStore());
        var ticker = new ManualTicker();
        var platform = new FakePlatform();
        var files = new FilesViewModel(sites, new Ferry.Mobile.Services.MobileDialogService(new ImmediateDispatcher()), ticker,
            () => new AppSettings(), phone.Fs, platform.Storage, () => defaultRoot, new ImmediateDispatcher());
        return (files, sites, ticker, dir);
    }

    private static async Task<Site> Connect(FilesViewModel files, SiteStore sites, LoopbackFtp server)
    {
        var site = sites.Save("Gaming PC", server.Profile(), kind: SiteKind.PC);
        await files.OpenSiteAsync(site);
        Assert.True(files.Connection.IsConnected);
        return site;
    }

    [AvaloniaFact]
    public async Task Every_item_in_the_files_menu_does_its_job_when_tapped()
    {
        using var platform = new FakePlatform();
        platform.FakeStorage.Trees.Add(new GrantedTree("k1", FakeSafDocuments.Tree, "Download"));
        using (var w0 = platform.FakeStorage.Docs.Create(FakeSafDocuments.Tree, "root", "a.txt", false) is { } d
            ? platform.FakeStorage.Docs.Open(FakeSafDocuments.Tree, d.Id, SafOpen.Write) : null) w0!.Write([1]);
        var app = Ui.Compose(platform);
        app.FilesPage.ShowPhone = true;
        await app.FilesPage.Phone.NavigateAsync("saf:k1");
        var w = Ui.Host(new Ferry.Mobile.Views.FilesView { DataContext = app.FilesPage });
        var more = Ui.Buttons(w).Single(b => b.Content as string == "⋮");

        Ui.Tap(Ui.Item(Ui.OpenMenu(more), "New folder"));
        var prompt = Assert.IsType<PromptSheet>(app.Dialogs.Top);
        prompt.Text = "clips";
        prompt.OkCommand.Execute(null);
        await Until(() => platform.FakeStorage.Docs.Names().Contains("clips"));

        await Until(() => app.FilesPage.Phone.Entries.Any(e => e.Name == "clips")); // listed again: that clears the selection
        app.FilesPage.Phone.Selected.Add(app.FilesPage.Phone.Entries.Single(e => e.Name == "a.txt"));
        Ui.Tap(Ui.Item(Ui.OpenMenu(more), "Rename"));
        var rename = Assert.IsType<PromptSheet>(app.Dialogs.Top);
        rename.Text = "b.txt";
        rename.OkCommand.Execute(null);
        await Until(() => platform.FakeStorage.Docs.Names().Contains("b.txt"));

        await Until(() => app.FilesPage.Phone.Entries.Any(e => e.Name == "b.txt"));
        app.FilesPage.Phone.Selected.Clear();
        app.FilesPage.Phone.Selected.Add(app.FilesPage.Phone.Entries.Single(e => e.Name == "b.txt"));
        Ui.Tap(Ui.Item(Ui.OpenMenu(more), "Delete"));
        Assert.IsType<ConfirmSheet>(app.Dialogs.Top).YesCommand.Execute(null);
        await Until(() => !platform.FakeStorage.Docs.Names().Contains("b.txt"));
        await Until(() => app.FilesPage.Phone.Entries.All(e => e.Name != "b.txt")); // the fake is still being listed until then

        platform.FakeStorage.Docs.Create(FakeSafDocuments.Tree, "root", "new.txt", false);
        Ui.Tap(Ui.Item(Ui.OpenMenu(more), "Refresh"));
        await Until(() => app.FilesPage.Phone.Entries.Any(e => e.Name == "new.txt"));

        platform.FakeStorage.NextPick = new GrantedTree("k2", FakeSafDocuments.Tree + "/2", "DCIM");
        Ui.Tap(Ui.Item(Ui.OpenMenu(more), "Add folder…"));
        await Until(() => platform.FakeStorage.Trees.Count == 2);
    }

    [AvaloniaFact]
    public async Task The_phone_pane_lists_roots_then_folders_through_the_composite()
    {
        var phone = new Phone();
        phone.Docs.Create(FakeSafDocuments.Tree, "root", "clips", folder: true);
        var (files, _, _, _) = Make(phone);
        Assert.True(await files.Phone.NavigateAsync(""));
        Assert.True(files.Phone.IsAtRoot);
        Assert.Equal(["DCIM", "Download"], files.Phone.Entries.Select(e => e.Name).Order());
        Assert.True(await files.Phone.NavigateAsync("saf:k1"));
        var clips = Assert.Single(files.Phone.Entries);
        Assert.Equal(("clips", "saf:k1/clips", true), (clips.Name, clips.FullPath, clips.IsDirectory));
        Assert.Equal(["Phone", "Download"], files.Phone.Breadcrumbs.Select(b => b.Label));
        Assert.True(files.Phone.GoUp());
        await Until(() => files.Phone.IsAtRoot);
        Assert.False(files.Phone.GoUp());
    }

    [AvaloniaFact]
    public async Task Download_lands_in_the_phone_folder_shown()
    {
        await using var server = await LoopbackFtp.StartAsync();
        File.WriteAllBytes(Path.Combine(server.Root, "match.mp4"), [1, 2, 3, 4]);
        var phone = new Phone();
        var (files, sites, _, _) = Make(phone);
        await Connect(files, sites, server);
        await files.Phone.NavigateAsync("saf:k1");
        await files.Remote.NavigateAsync("/");
        files.Remote.Selected.Add(files.Remote.Entries.Single(e => e.Name == "match.mp4"));
        await files.DownloadSelectedAsync();
        await files.Connection.Queue!.WhenIdleAsync(Ct);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, phone.Docs.Bytes("match.mp4"));
        Assert.Equal(["match.mp4"], phone.Docs.Names());
    }

    [AvaloniaFact]
    public async Task Download_from_the_root_list_goes_to_the_default_download_folder()
    {
        await using var server = await LoopbackFtp.StartAsync();
        File.WriteAllBytes(Path.Combine(server.Root, "a.bin"), [7]);
        var phone = new Phone();
        var (files, sites, _, _) = Make(phone, defaultRoot: "saf:k1");
        await Connect(files, sites, server);
        await files.Phone.NavigateAsync("");
        await files.Remote.NavigateAsync("/");
        files.Remote.Selected.Add(files.Remote.Entries.Single());
        await files.DownloadSelectedAsync();
        await files.Connection.Queue!.WhenIdleAsync(Ct);
        Assert.Equal(new byte[] { 7 }, phone.Docs.Bytes("a.bin"));
    }

    [AvaloniaFact]
    public async Task Upload_of_a_phone_folder_walks_it_through_the_composite()
    {
        await using var server = await LoopbackFtp.StartAsync();
        var phone = new Phone();
        var fs = phone.Fs();
        fs.CreateFolder("saf:k1/clips/raw");
        using (var w = fs.OpenWrite("saf:k1/clips/a.mp4", FsWriteMode.Truncate)) w.Write([1, 1]);
        using (var w = fs.OpenWrite("saf:k1/clips/raw/b.mp4", FsWriteMode.Truncate)) w.Write([2, 2, 2]);
        var (files, sites, _, _) = Make(phone);
        await Connect(files, sites, server);
        await files.Remote.NavigateAsync("/");
        await files.Phone.NavigateAsync("saf:k1");
        files.Phone.Selected.Add(files.Phone.Entries.Single(e => e.Name == "clips"));
        await files.UploadSelectedAsync();
        await files.Connection.Queue!.WhenIdleAsync(Ct);
        Assert.Equal(new byte[] { 1, 1 }, File.ReadAllBytes(Path.Combine(server.Root, "clips", "a.mp4")));
        Assert.Equal(new byte[] { 2, 2, 2 }, File.ReadAllBytes(Path.Combine(server.Root, "clips", "raw", "b.mp4")));
    }

    [AvaloniaFact]
    public void The_switch_shows_one_pane_and_its_action()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var w = Ui.Phone(app);
        app.Shell.Tab = MobileTab.Files;
        app.FilesPage.ShowPhone = true;
        w.UpdateLayout();
        Assert.Contains("Upload", Ui.ButtonTexts(w));
        Assert.DoesNotContain("Download to Phone", Ui.ButtonTexts(w));
        app.FilesPage.ShowPhone = false;
        w.UpdateLayout();
        Assert.Contains("Download to Phone", Ui.ButtonTexts(w));
        Assert.DoesNotContain("Upload", Ui.ButtonTexts(w));
        Assert.Contains("Phone", Ui.ButtonTexts(w));
        Assert.Contains("Remote", Ui.ButtonTexts(w));
    }

    [AvaloniaFact]
    public async Task Long_press_starts_multi_select_and_download_takes_all_selected()
    {
        await using var server = await LoopbackFtp.StartAsync();
        foreach (var n in new[] { "a.bin", "b.bin", "c.bin" }) File.WriteAllBytes(Path.Combine(server.Root, n), [9]);
        var phone = new Phone();
        var (files, sites, _, _) = Make(phone);
        await Connect(files, sites, server);
        await files.Phone.NavigateAsync("saf:k1");
        await files.Remote.NavigateAsync("/");
        var entries = files.Remote.Entries.ToList();
        files.Tap(entries[0]);
        Assert.Equal([entries[0]], files.Remote.Selected); // a tap selects one file
        files.Tap(entries[1]);
        Assert.Equal([entries[1]], files.Remote.Selected);
        files.LongPress(entries[0]);
        Assert.True(files.SelectMode);
        Assert.Equal([entries[0]], files.Remote.Selected); // long-press starts a fresh selection with that row
        files.Tap(entries[2]); // in select mode a tap adds…
        files.Tap(entries[1]);
        files.Tap(entries[1]); // …or removes
        Assert.Equal(["a.bin", "c.bin"], files.Remote.Selected.Select(e => e.Name).Order());
        await files.DownloadSelectedAsync();
        Assert.False(files.SelectMode);
        await files.Connection.Queue!.WhenIdleAsync(Ct);
        Assert.Equal(["a.bin", "c.bin"], phone.Docs.Names().Order());
    }

    /// <summary>Reads nothing until the transfer is cancelled (paused).</summary>
    private sealed class StuckStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { Thread.Sleep(Timeout.Infinite); return 0; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [AvaloniaFact]
    public async Task Pause_active_pauses_running_and_queued_transfers()
    {
        await using var server = await LoopbackFtp.StartAsync();
        var phone = new Phone();
        foreach (var p in new[] { "saf:k2/clip.mkv", "saf:k2/clip2.mkv" })
            using (var w = phone.Dcim.OpenWrite(p, FsWriteMode.Truncate)) w.Write(new byte[4096]);
        phone.Dcim.WrapRead = s => new StuckStream(s);
        var (files, sites, _, _) = Make(phone);
        await Connect(files, sites, server);
        var q = files.Connection.Queue!;
        var a = q.EnqueueUpload("saf:k2/clip.mkv", "/clip.mkv");
        var b = q.EnqueueUpload("saf:k2/clip2.mkv", "/clip2.mkv");
        await Until(() => a.State == TransferState.Running);
        files.PauseActive();
        await Until(() => a.State == TransferState.Paused && b.State == TransferState.Paused);
    }

    [AvaloniaFact]
    public async Task The_remote_root_breadcrumb_reads_a_single_slash()
    {
        await using var server = await LoopbackFtp.StartAsync();
        Directory.CreateDirectory(Path.Combine(server.Root, "Games"));
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var site = app.Sites.Save("Gaming PC", server.Profile(), kind: SiteKind.PC);
        var w = Ui.Phone(app);
        app.Shell.Tab = MobileTab.Files;
        await app.FilesPage.OpenSiteAsync(site);
        await app.FilesPage.Remote.NavigateAsync("/");
        w.UpdateLayout();
        Assert.DoesNotContain("/ /", Ui.Texts(w));
        Assert.Contains("/", Ui.Texts(w));
        await app.FilesPage.Remote.NavigateAsync("/Games");
        w.UpdateLayout();
        Assert.Contains("Games", Ui.Texts(w));
        Assert.DoesNotContain("/ /", Ui.Texts(w));
    }

    [AvaloniaFact]
    public async Task Back_in_select_mode_ends_it_before_going_up()
    {
        var phone = new Phone();
        phone.Docs.Create(FakeSafDocuments.Tree, "root", "a.txt", folder: false);
        var (files, _, _, _) = Make(phone);
        files.ShowPhone = true;
        await files.Phone.NavigateAsync("saf:k1");
        files.LongPress(files.Phone.Entries.Single());
        Assert.True(files.GoUp());
        Assert.False(files.SelectMode);
        Assert.Empty(files.Phone.Selected);
        Assert.Equal("saf:k1", files.Phone.Path);
        Assert.True(files.GoUp());
        await Until(() => files.Phone.IsAtRoot);
        Assert.False(files.GoUp());
    }

    [AvaloniaFact]
    public async Task A_revoked_root_fails_the_item_with_the_access_message()
    {
        await using var server = await LoopbackFtp.StartAsync();
        File.WriteAllBytes(Path.Combine(server.Root, "a.bin"), [1]);
        var phone = new Phone();
        var (files, sites, ticker, _) = Make(phone);
        await Connect(files, sites, server);
        await files.Phone.NavigateAsync("saf:k1");
        await files.Remote.NavigateAsync("/");
        files.Remote.Selected.Add(files.Remote.Entries.Single());
        phone.Docs.Revoked = true; // the user took the folder away in system settings
        await files.DownloadSelectedAsync();
        await files.Connection.Queue!.WhenIdleAsync(Ct);
        var item = files.Connection.Queue.Snapshot().Single();
        Assert.Equal(TransferState.Failed, item.State);
        ticker.Fire();
        await Until(() => files.Queue.Rows.Count == 1);
        Assert.Equal("Ferry no longer has access to Download.", files.Queue.Rows[0].Error);
    }
}
