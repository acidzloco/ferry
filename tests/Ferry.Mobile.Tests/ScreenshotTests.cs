using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Mobile.Tests;

/// <summary>
/// Renders the phone pages off-screen (Avalonia headless + Skia) into docs/screenshots/android-*.png when
/// FERRY_SCREENSHOTS points at that folder: 412×915 DIP at 2.625× (a Pixel-class phone), the viewer in landscape.
/// Never a capture of a desktop or a phone. Demo data only: made-up names and private addresses.
/// </summary>
public class ScreenshotTests
{
    private const double Scale = 2.625;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Save(Control root, string dir, string file)
    {
        for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); root.UpdateLayout(); }
        // The window itself at a phone's scale: rendering the page into a bitmap hides scaling bugs.
        var window = (Window)TopLevel.GetTopLevel(root)!;
        window.SetRenderScaling(Scale);
        Dispatcher.UIThread.RunJobs();
        using var shot = window.CaptureRenderedFrame()!;
        shot.Save(Path.Combine(dir, file), PngBitmapEncoderOptions.Default);
    }

    /// <summary>A 320×240 picture in Ferry mint, what the bundled check clip decodes to.</summary>
    private sealed class MintDecoder : IScreenDecoder
    {
        public DecodedFrame? Decode(EncodedFrame frame)
        {
            var px = new byte[320 * 240 * 4];
            for (var i = 0; i < px.Length; i += 4) (px[i], px[i + 1], px[i + 2], px[i + 3]) = ((byte)0xC0, (byte)0xE3, (byte)0x5F, (byte)255);
            return new DecodedFrame(frame.PtsMs, 320, 240, px);
        }
        public void Dispose() { }
    }

    /// <summary>A sound device that asks for samples once, like a real one starting up.</summary>
    private sealed class PullingAudio : IAudioOutput
    {
        public bool Muted { get; set; }
        public int LatencyMs => 20;
        public event Action<string>? Failed { add { } remove { } }
        public void Start(Func<Memory<short>, int> read) => read(new short[960]);
        public void Dispose() { }
    }

    /// <summary>A made-up host desktop: a dark gradient with a few window shapes (drawn here, not captured).</summary>
    private sealed class DemoDesktopDecoder : IScreenDecoder
    {
        public DecodedFrame? Decode(EncodedFrame frame)
        {
            const int w = 1280, h = 720;
            var px = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var o = (y * w + x) * 4;
                    var (r, g, b) = ((byte)(16 + y * 20 / h), (byte)(22 + y * 30 / h), (byte)(34 + x * 40 / w));
                    if (x is > 120 and < 760 && y is > 90 and < 500) (r, g, b) = y < 120 ? ((byte)40, (byte)46, (byte)56) : ((byte)28, (byte)32, (byte)40);
                    if (x is > 820 and < 1180 && y is > 160 and < 420) (r, g, b) = y < 190 ? ((byte)40, (byte)46, (byte)56) : ((byte)95, (byte)227, (byte)192);
                    if (y > 680) (r, g, b) = (20, 24, 30);
                    (px[o], px[o + 1], px[o + 2], px[o + 3]) = (b, g, r, 255);
                }
            return new DecodedFrame(frame.PtsMs, w, h, px);
        }
        public void Dispose() { }
    }

    private static void Put(FakeSafDocuments docs, string name, int bytes, string parent = "root")
    {
        var d = docs.Create(FakeSafDocuments.Tree, parent, name, folder: false);
        using var s = docs.Open(FakeSafDocuments.Tree, d.Id, SafOpen.Truncate);
        s.Write(new byte[bytes]);
    }

    private static async Task Until(Func<bool> cond, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!cond() && DateTime.UtcNow < until) { await Task.Delay(20, Ct); Dispatcher.UIThread.RunJobs(); }
    }

    [AvaloniaFact]
    public async Task Render_phone_pages()
    {
        var outDir = Environment.GetEnvironmentVariable("FERRY_SCREENSHOTS");
        if (string.IsNullOrEmpty(outDir)) return;
        Directory.CreateDirectory(outDir);

        using var platform = new FakePlatform
        {
            Decoder = () => new MintDecoder(),
            Audio = () => new PullingAudio(),
            DeclaredPermissions = ["android.permission.INTERNET", "android.permission.ACCESS_NETWORK_STATE",
                "android.permission.MANAGE_EXTERNAL_STORAGE", "android.permission.FOREGROUND_SERVICE",
                "android.permission.FOREGROUND_SERVICE_DATA_SYNC", "android.permission.POST_NOTIFICATIONS", "android.permission.WAKE_LOCK"],
        };
        var docs = platform.FakeStorage.Docs;
        var shots = docs.Create(FakeSafDocuments.Tree, "root", "Screenshots", folder: true);
        Put(docs, "holiday-2026.mp4", 48_000_000);
        Put(docs, "boarding-pass.pdf", 210_000);
        Put(docs, "game-clip.png", 3_400_000, shots.Id);
        platform.FakeStorage.Trees.Add(new GrantedTree("k1", FakeSafDocuments.Tree, "Download"));
        await using var server = await LoopbackFtp.StartAsync();
        Directory.CreateDirectory(Path.Combine(server.Root, "Games"));
        Directory.CreateDirectory(Path.Combine(server.Root, "Videos"));
        File.WriteAllBytes(Path.Combine(server.Root, "trailer.mkv"), new byte[300_000_000]);
        File.WriteAllBytes(Path.Combine(server.Root, "save-backup.zip"), new byte[1_200_000]);
        File.WriteAllBytes(Path.Combine(server.Root, "readme.txt"), new byte[2_000]);

        var ticker = new ManualTicker();
        var app = new MobileComposition(platform, new Ferry.App.Services.AvaloniaUiDispatcher(), null, null, ticker,
            discoveryTransport: () => new Ferry.Core.Tests.TestUtil.SilentMdns(), // never this network's real devices
            probe: (host, _, _) => Task.FromResult(host is "192.168.1.20" or "192.168.1.30"));
        app.Sites.Save("Gaming PC", new ConnectionProfile("192.168.1.20", 21, Protocol.FtpsExplicit, "ali"), kind: SiteKind.PC);
        app.Sites.Save("PS5", new ConnectionProfile("192.168.1.40", 2121, Protocol.Ftp, "", MaxConnections: 1), kind: SiteKind.PS5);
        app.Sites.Save("Home NAS", new ConnectionProfile("192.168.1.30", 22, Protocol.Sftp, "ali"), kind: SiteKind.Other);
        app.SitesPage.Reload();
        app.SettingsPage.DeviceName = "Pixel 9";
        var w = Ui.Phone(app);
        var root = (Control)w.Content!;
        await app.HomePage.Presence.CheckNowAsync();
        var gaming = app.Sites.Sites.Single(s => s.Name == "Gaming PC").Id;
        IReadOnlyList<LiveTransfer> moving =
            [new(gaming, Guid.NewGuid(), "holiday-2026.mp4", true, TransferState.Running, 1_000_000_000, 640_000_000, 48_000_000)];
        var live = typeof(MapViewModel).GetField("_live", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var real = live.GetValue(app.HomePage.Map);
        live.SetValue(app.HomePage.Map, () => moving); // a made-up file under way
        ticker.Fire();
        Dispatcher.UIThread.RunJobs();
        Save(root, outDir, "android-home.png");
        app.HomePage.OpenMapCommand.Execute(null);
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Save(root, outDir, "android-map.png");
        app.HomePage.Edit.EditCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Save(root, outDir, "android-map-edit.png");
        app.HomePage.CloseMapCommand.Execute(null);
        live.SetValue(app.HomePage.Map, real);

        app.SitesPage.AddPs5Command.Execute(null);
        Save(root, outDir, "android-site-editor-ps5.png");
        app.Dialogs.CancelTop();

        // Files: a demo server on loopback stands in for the PC; the card's name is what the phone shows.
        var site = app.Sites.Save("Rig 4090", server.Profile(), kind: SiteKind.PC);
        app.Shell.Tab = MobileTab.Files;
        await app.FilesPage.Phone.NavigateAsync("saf:k1");
        app.FilesPage.ShowPhone = true;
        Save(root, outDir, "android-files-phone.png");
        var movie = app.FilesPage.Phone.Entries.First(e => !e.IsDirectory);
        app.FilesPage.LongPress(movie);
        app.FilesPage.BeginDrag();
        app.FilesPage.DragOver(app.FilesPage.DropTargets[0]);
        w.UpdateLayout();
        Save(root, outDir, "android-drag.png");
        await app.FilesPage.EndDragAsync(null);
        app.FilesPage.GoUp();
        _ = app.ShareAsync([new SharedFile("IMG_2041.jpg", 3, () => new MemoryStream(new byte[3])), new SharedFile("IMG_2042.jpg", 3, () => new MemoryStream(new byte[3]))]);
        await Until(() => app.Dialogs.Top is SendToSheet);
        w.UpdateLayout();
        Save(root, outDir, "android-share.png");
        app.Dialogs.CancelTop();
        await app.FilesPage.OpenSiteAsync(site);
        await app.FilesPage.Remote.NavigateAsync("/");
        Save(root, outDir, "android-files-remote.png");

        var q = app.FilesPage.Connection.Queue!;
        q.EnqueueDownload("/save-backup.zip", "saf:k1/save-backup.zip");
        q.EnqueueDownload("/readme.txt", "saf:k1/readme.txt");
        await q.WhenIdleAsync(Ct);
        var big = q.EnqueueDownload("/trailer.mkv", "saf:k1/trailer.mkv");
        await Until(() => big.TransferredBytes > 20_000_000 || big.State is TransferState.Completed or TransferState.Failed);
        q.Pause(big.Id);
        await Until(() => big.State == TransferState.Paused);
        app.Shell.Tab = MobileTab.Queue;
        ticker.Fire();
        await Task.Delay(200, Ct);
        Save(root, outDir, "android-queue.png");

        app.Shell.Tab = MobileTab.Settings;
        Save(root, outDir, "android-settings.png");

        var check = new DeviceCheckViewModel(app, TimeProvider.System, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "check-clip.h264")));
        var shown = app.Dialogs.ShowSheetAsync(check);
        await check.RunCommand.ExecuteAsync(null);
        Save(root, outDir, "android-device-check.png");
        check.CloseCommand.Execute(null);
        await shown;
        w.Close();

        // The viewer, landscape, over a made-up desktop picture.
        var connection = new FakeConnection();
        var viewer = new ScreenViewerViewModel(new ScreenViewerTarget("Rig 4090", "192.168.1.20", 2122, "AA", null, null),
            _ => connection, () => new DemoDesktopDecoder(), app.Dialogs, new Ferry.App.Services.AvaloniaUiDispatcher(), _ => { },
            new FakeTimeProvider(), _ => { }, () => new PullingAudio());
        var view = new ViewerView { DataContext = viewer };
        var vw = Ui.Host(view, 915, 412);
        await viewer.StartAsync();
        connection.RaiseAudioState(new Ferry.Screen.Protocol.AudioState(true));
        connection.Frames.Writer.TryWrite(new EncodedFrame(0, true, new byte[] { 0, 0, 0, 1, 0x65 }));
        await Until(() => viewer.HasSound);
        await Task.Delay(300, Ct);
        Save(view, outDir, "android-viewer.png");
        vw.Close();
        await viewer.DisconnectCommand.ExecuteAsync(null);
    }
}
