using System.Security;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Transfer;
using Ferry.Core.Tests.TestUtil;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;

namespace Ferry.Mobile.Tests;

/// <summary>Files to a device: dragged in Files, or shared from another app.</summary>
public class SendToTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task Until(Func<bool> done, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, "timed out");
            await Task.Delay(5, Ct);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static SharedFile Text(string name, string text, bool sized = true) =>
        new(name, sized ? text.Length : null, () => new MemoryStream(Encoding.UTF8.GetBytes(text)));

    private static void PhoneFile(FakePlatform platform, params string[] names)
    {
        platform.FakeStorage.Trees.Add(new GrantedTree("k1", FakeSafDocuments.Tree, "Download"));
        foreach (var name in names)
        {
            var doc = platform.FakeStorage.Docs.Create(FakeSafDocuments.Tree, "root", name, folder: false);
            using var s = platform.FakeStorage.Docs.Open(FakeSafDocuments.Tree, doc.Id, SafOpen.Truncate);
            s.Write(Encoding.UTF8.GetBytes("phone " + name));
        }
    }

    private static Point Middle(Visual v, Visual root) => v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height / 2), root)!.Value;

    private static Border Row(Window w, string name) =>
        w.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("row") && b.IsEffectivelyVisible && Ui.Texts(b).Contains(name));

    // ---- drag ----

    [AvaloniaFact]
    public async Task A_long_press_and_move_shows_the_strip_and_a_drop_sends_the_file()
    {
        await using var server = await LoopbackFtp.StartAsync();
        using var platform = new FakePlatform();
        PhoneFile(platform, "a.txt", "b.txt");
        var app = Ui.Compose(platform);
        app.Sites.Save("Rig", server.Profile(), kind: SiteKind.PC);
        app.SitesPage.Reload();
        app.Shell.Tab = MobileTab.Files;
        await app.FilesPage.Phone.NavigateAsync("saf:k1");
        var w = Ui.Phone(app);
        var from = Middle(Row(w, "b.txt"), w);

        var finger = w.TouchBegin(from);
        await Until(() => app.FilesPage.SelectMode); // the long press
        Assert.False(app.FilesPage.IsDragging);
        w.TouchMove(finger, from + new Vector(0, -30));
        Dispatcher.UIThread.RunJobs();
        Assert.True(app.FilesPage.IsDragging);
        w.UpdateLayout();
        var tile = w.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("drop"));
        w.TouchMove(finger, Middle(tile, w));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Send b.txt to Rig", app.FilesPage.DropText);
        w.TouchEnd(finger, Middle(tile, w));
        Dispatcher.UIThread.RunJobs();
        Assert.False(app.FilesPage.IsDragging);
        Assert.False(app.FilesPage.SelectMode);

        var sent = Path.Combine(server.Root, "Ferry", "b.txt");
        await Until(() => app.Sender.Queues.Any(q => q.Queue.Snapshot().Any(i => i.State == TransferState.Completed)));
        Assert.Equal("phone b.txt", File.ReadAllText(sent));
        Assert.False(File.Exists(Path.Combine(server.Root, "Ferry", "a.txt")));
        await Until(() => app.FilesPage.Notice?.StartsWith("On the way to Rig", StringComparison.Ordinal) == true);
        w.Close();
        await app.Sender.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task A_long_press_without_a_move_still_selects_and_letting_go_elsewhere_sends_nothing()
    {
        using var platform = new FakePlatform();
        PhoneFile(platform, "a.txt", "b.txt");
        var app = Ui.Compose(platform);
        app.Sites.Save("Rig", new ConnectionProfile("192.168.1.20", 2121, Protocol.Ftp, "u"), kind: SiteKind.PC);
        app.SitesPage.Reload();
        app.Shell.Tab = MobileTab.Files;
        await app.FilesPage.Phone.NavigateAsync("saf:k1");
        var w = Ui.Phone(app);
        var from = Middle(Row(w, "b.txt"), w);
        var finger = w.TouchBegin(from);
        await Until(() => app.FilesPage.SelectMode);
        w.TouchEnd(finger, from);
        Dispatcher.UIThread.RunJobs();
        Assert.False(app.FilesPage.IsDragging);
        Assert.Equal("b.txt", Assert.Single(app.FilesPage.Phone.Selected).Name);

        from = Middle(Row(w, "a.txt"), w); // a second press on the same spot would be a double tap
        finger = w.TouchBegin(from);
        await Until(() => app.FilesPage.Phone.Selected.Count == 2); // the hold again, already selecting
        w.TouchMove(finger, from + new Vector(0, 40));
        Dispatcher.UIThread.RunJobs();
        Assert.True(app.FilesPage.IsDragging);
        w.TouchEnd(finger, from + new Vector(0, 200));
        Dispatcher.UIThread.RunJobs();
        Assert.False(app.FilesPage.IsDragging);
        Assert.True(app.FilesPage.SelectMode); // the selection is kept
        Assert.Empty(app.Sender.Queues);
        w.Close();
    }

    // ---- Share → Ferry ----

    [AvaloniaFact]
    public async Task A_share_asks_for_a_device_and_the_pick_sends_every_file()
    {
        await using var server = await LoopbackFtp.StartAsync();
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        app.Sites.Save("Rig", server.Profile(), kind: SiteKind.PC);
        app.SitesPage.Reload();
        var w = Ui.Phone(app);
        var sharing = app.ShareAsync([Text("a.txt", "one"), Text("a.txt", "two!"), Text("../../x", "climb", sized: false)]);
        await Until(() => app.Dialogs.Top is SendToSheet);
        w.UpdateLayout();
        var sheet = (SendToSheet)app.Dialogs.Top!;
        Assert.Equal("3 files", sheet.FilesText);
        Assert.Contains("Send to", Ui.Texts(w));
        Assert.True(app.HomePage.Presence.IsActive);
        await sheet.PickCommand.ExecuteAsync(Assert.Single(sheet.Devices));
        await sharing;
        Assert.Equal(MobileTab.Queue, app.Shell.Tab);
        var queue = Assert.Single(app.Sender.Queues).Queue;
        await queue.WhenIdleAsync(Ct);
        Assert.All(queue.Snapshot(), i => Assert.Equal(TransferState.Completed, i.State));
        string Got(string name) => File.ReadAllText(Path.Combine(server.Root, "Ferry", name));
        Assert.Equal(("one", "two!", "climb"), (Got("a.txt"), Got("a (2).txt"), Got("x")));
        w.Close();
        await app.Sender.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Without_devices_it_says_add_one_first_and_without_files_it_says_so()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var w = Ui.Phone(app);
        var sharing = app.ShareAsync([Text("a.txt", "one")]);
        await Until(() => app.Dialogs.Top is SendToSheet);
        w.UpdateLayout();
        Assert.Contains(Ui.Texts(w), t => t.StartsWith("Add a device first", StringComparison.Ordinal));
        Assert.True(app.Shell.HandleBack());
        await sharing;
        Assert.Equal(MobileTab.Home, app.Shell.Tab);
        _ = app.ShareAsync([]);
        Assert.IsType<ErrorSheet>(app.Dialogs.Top);
        app.Dialogs.CancelTop();
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_device_that_does_not_answer_keeps_the_sheet_open_with_the_reason()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        app.Sites.Save("Rig", new ConnectionProfile("127.0.0.1", 1, Protocol.Ftp, "u"), kind: SiteKind.PC);
        app.SitesPage.Reload();
        var sharing = app.ShareAsync([Text("a.txt", "one")]);
        await Until(() => app.Dialogs.Top is SendToSheet);
        var sheet = (SendToSheet)app.Dialogs.Top!;
        await sheet.PickCommand.ExecuteAsync(sheet.Devices[0]);
        Assert.Equal("Rig is not answering. Start its Ferry server and try again.", sheet.Message);
        Assert.False(sheet.IsBusy);
        Assert.Same(sheet, app.Dialogs.Top);
        sheet.Cancel();
        await sharing;
    }

    [AvaloniaFact]
    public async Task A_permission_that_is_gone_fails_the_file_with_what_to_do()
    {
        await using var server = await LoopbackFtp.StartAsync();
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var site = app.Sites.Save("Rig", server.Profile(), kind: SiteKind.PC);
        var paths = app.Shared.Add([new SharedFile("photo.jpg", 10, () => throw new SecurityException("Permission Denial"))]);
        Assert.True((await app.Sender.SendAsync(site.Id, paths, Ct)).Ok);
        var queue = app.Sender.Queues.Single().Queue;
        await queue.WhenIdleAsync(Ct);
        var item = queue.Snapshot().Single();
        Assert.Equal(TransferState.Failed, item.State);
        Assert.Equal("Android no longer lets Ferry read photo.jpg. Share it again.", item.Error);
        await app.Sender.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Sent_files_keep_the_transfer_service_and_the_app_alive_until_done()
    {
        await using var server = await LoopbackFtp.StartAsync();
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var site = app.Sites.Save("Rig", server.Profile(), kind: SiteKind.PC);
        using var go = new ManualResetEventSlim();
        var paths = app.Shared.Add([new SharedFile("slow.bin", 3, () => { go.Wait(Ct); return new MemoryStream([1, 2, 3]); })]);
        await app.Sender.SendAsync(site.Id, paths, Ct);
        await Until(() => app.FilesPage.Activity().Running == 1);
        Assert.True(app.Shell.HandleBack()); // Home: kept open behind the other apps
        Assert.Contains("back", platform.Calls);
        go.Set();
        await app.Sender.Queues.Single().Queue.WhenIdleAsync(Ct);
        Assert.Equal(0, app.FilesPage.Activity().Running);
        Assert.False(app.Shell.HandleBack());
        await app.Sender.DisposeAsync();
    }

    // ---- what may be read, and under which name ----

    [Theory]
    [InlineData("content", "media", true)]
    [InlineData("content", "10@com.whatsapp.provider.media", true)]
    [InlineData("file", "", false)]
    [InlineData("file", "media", false)]
    [InlineData("android.resource", "x", false)]
    [InlineData(null, null, false)]
    [InlineData("content", "io.github.acidzloco.ferry.files", false)]
    [InlineData("content", "0@io.github.acidzloco.ferry.files", false)]
    public void Only_other_apps_content_streams_are_read(string? scheme, string? authority, bool allowed) =>
        Assert.Equal(allowed, SharedFiles.MayRead(scheme, authority));

    [Theory]
    [InlineData("photo.jpg", "photo.jpg")]
    [InlineData("../../x", "x")]
    [InlineData("a/b", "b")]
    [InlineData("a\\b.txt", "b.txt")]
    [InlineData("12:30.mp4", "12_30.mp4")]
    [InlineData("..", "file")]
    [InlineData("a/", "file")]
    [InlineData(null, "file")]
    public void A_shared_name_is_only_its_last_part(string? given, string expected) => Assert.Equal(expected, SharedFiles.CleanName(given));

    [Fact]
    public void Shared_files_are_read_only_and_only_by_their_own_path()
    {
        var shared = new SharedFiles(new CompositeFileSystem([]));
        var path = shared.Add([Text("a.txt", "one", sized: false)]).Single();
        Assert.Equal(3, shared.Stat(path)!.Size);
        using (var s = shared.OpenRead(path, 1)) Assert.Equal('n', s.ReadByte());
        Assert.Null(shared.Stat("share:1/other.txt"));
        Assert.Throws<FileNotFoundException>(() => shared.OpenRead("share:1/../a.txt"));
        Assert.Throws<UnauthorizedAccessException>(() => shared.OpenWrite(path, FsWriteMode.Truncate));
        Assert.Throws<UnauthorizedAccessException>(() => shared.DeleteFile(path));
        Assert.Throws<UnauthorizedAccessException>(() => shared.OpenRead("/data/data/x")); // phone storage rules as before
    }
}
