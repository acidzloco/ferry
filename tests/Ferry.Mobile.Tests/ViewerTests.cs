using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.Views;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Mobile.Tests;

public class ViewerTests
{
    private static async Task Until(Func<bool> cond)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!cond() && DateTime.UtcNow < until) await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.True(cond());
    }

    [AvaloniaFact]
    public async Task Screen_opens_the_viewer_rotatable_full_screen_and_closing_gives_the_window_back()
    {
        using var platform = new FakePlatform();
        var connection = new FakeConnection();
        (string Host, int Port, string? Pin)? asked = null;
        var app = Ui.Compose(platform, (h, p, pin) => { asked = (h, p, pin); return connection; }, new FakeTimeProvider());
        var site = app.Sites.Save("Gaming PC", new ConnectionProfile("192.168.1.20", 21, Protocol.Ftp, "ali"), kind: SiteKind.PC);
        app.Sites.UpdateScreen(site.Id, fingerprint: "AB:CD");
        app.SitesPage.Reload();
        var w = Ui.Phone(app);
        app.SitesPage.ViewScreenCommand.Execute(app.SitesPage.Sites.Single());
        var viewer = Assert.IsType<ScreenViewerViewModel>(app.Shell.Overlay);
        await Until(() => viewer.State == ViewerState.Streaming);
        Assert.Equal(("192.168.1.20", Site.DefaultScreenPort, (string?)"AB:CD"), asked);
        Assert.Equal(["orientation:User", "orientation:Sensor", "fullscreen:True"], platform.Calls.Take(3));
        w.UpdateLayout();
        Assert.Contains("Close", Ui.ButtonTexts(w));
        viewer.DisconnectCommand.Execute(null);
        await Until(() => app.Shell.Overlay == null);
        Assert.True(connection.Disposed);
        Assert.Equal("orientation:User", platform.Calls.Last(c => c.StartsWith("orientation:"))); // Home turns too
        Assert.Equal("fullscreen:False", platform.Calls.Last(c => c.StartsWith("fullscreen:")));
    }

    [AvaloniaFact]
    public void The_viewer_copies_each_frame_before_returning()
    {
        var image = new ZoomPanImage();
        Ui.Host(image, 200, 200);
        var frame = new DecodedFrame(0, 4, 2, Enumerable.Repeat((byte)0x11, 4 * 2 * 4).ToArray());
        image.Show(frame);
        Array.Fill(frame.Bgra, (byte)0x22); // the decoder reuses its buffer for the next picture
        Assert.Equal(new PixelSize(4, 2), image.Bitmap!.PixelSize);
        Assert.Equal(0x11, image.PixelAt(3, 1)[0]);
    }

    [AvaloniaFact]
    public void Double_tap_fits_and_zoom_stays_between_1x_and_4x()
    {
        var image = new ZoomPanImage();
        Ui.Host(image, 200, 200);
        image.Show(new DecodedFrame(0, 4, 2, new byte[32]));
        image.ZoomBy(10, new Point(100, 100));
        Assert.Equal(4, image.Zoom);
        image.ZoomBy(0.01, new Point(100, 100));
        Assert.Equal(1, image.Zoom);
        image.ZoomBy(2, new Point(50, 50));
        image.PanBy(new Vector(30, 0));
        Assert.NotEqual(default, image.Offset);
        image.Fit();
        Assert.Equal((1d, default(Vector)), (image.Zoom, image.Offset));
    }

    [AvaloniaFact]
    public async Task Viewer_states_render()
    {
        var connection = new FakeConnection();
        var connected = new TaskCompletionSource<VideoConfig>();
        IProgress<string>? status = null;
        connection.OnConnect = (_, s) => { status = s; return connected.Task; };
        var viewer = new ScreenViewerViewModel(new ScreenViewerTarget("Gaming PC", "192.168.1.20", 2122, "AA", null, null),
            _ => connection, () => new FakeDecoder(), new Ferry.Mobile.Services.MobileDialogService(new ImmediateDispatcher()),
            new Ferry.App.Services.AvaloniaUiDispatcher(), _ => { }, new FakeTimeProvider(), _ => { }, () => new FakeAudio());
        var view = new ViewerView { DataContext = viewer };
        var w = Ui.Host(view, 915, 412);

        var starting = viewer.StartAsync();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Assert.Contains("Connecting to 192.168.1.20…", Ui.Texts(w));

        status!.Report("Waiting for the host to allow this device…");
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Assert.Equal(ViewerState.Waiting, viewer.State);
        Assert.Contains("Waiting for the host to allow this device…", Ui.Texts(w));

        connected.SetResult(new VideoConfig("h264", 1280, 720, 30, 4_000_000));
        await starting;
        connection.Pause(true);
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Assert.Contains(ScreenViewerViewModel.PausedText, Ui.Texts(w));
        Assert.DoesNotContain("Mute", Ui.ButtonTexts(w)); // no sound from the host
        connection.Pause(false);
        Dispatcher.UIThread.RunJobs();

        var slider = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.Slider>().Single(c => c.Name == "SoundLevelSlider");
        Assert.False(slider.IsEffectivelyVisible); // no sound, no level
        connection.RaiseAudioState(new AudioState(true));
        await Until(() => viewer.HasSound);
        w.UpdateLayout();
        Assert.Contains("Mute", Ui.ButtonTexts(w));
        Assert.True(slider.IsEffectivelyVisible);
        Assert.Equal(200, slider.Maximum);
        slider.Value = 50;
        Assert.Equal(50, viewer.SoundLevel);

        connection.End(new ScreenEndedException("stopped"));
        await Until(() => viewer.State == ViewerState.Ended);
        w.UpdateLayout();
        Assert.Contains(viewer.StatusText, Ui.Texts(w));
        Assert.DoesNotContain(ScreenViewerViewModel.PausedText, Ui.Texts(w));
    }

    [Fact]
    public void The_phone_asks_for_the_monitor_picker_but_never_for_control()
    {
        using var platform = new FakePlatform();
        var client = Services.MobileComposition.CreateScreenClient(platform, new Services.MobileDialogService(new ImmediateUi()), "Phone", "192.168.1.20", 2122, null);
        Assert.Contains(ScreenProtocol.FeatureMonitors, client.Features);
        Assert.Contains(ScreenProtocol.FeatureAudio, client.Features);
        Assert.DoesNotContain(ScreenProtocol.FeatureControl, client.Features);
    }

    [AvaloniaFact]
    public async Task The_phone_viewer_shows_the_monitor_picker_and_no_control()
    {
        using var platform = new FakePlatform();
        var connection = new FakeConnection();
        var app = Ui.Compose(platform, (_, _, _) => connection, new FakeTimeProvider());
        var site = app.Sites.Save("Trading PC", new ConnectionProfile("192.168.1.20", 21, Protocol.Ftp, "ali"), kind: SiteKind.PC);
        app.Sites.UpdateScreen(site.Id, fingerprint: "AB:CD");
        app.SitesPage.Reload();
        var w = Ui.Phone(app);
        app.SitesPage.ViewScreenCommand.Execute(app.SitesPage.Sites.Single());
        var viewer = Assert.IsType<ScreenViewerViewModel>(app.Shell.Overlay);
        await Until(() => viewer.State == ViewerState.Streaming);
        connection.RaiseMonitors(new MonitorList(
            [new MonitorEntry(0, "Monitor 1 — 1920×1080 (main)", 1920, 1080, true), new MonitorEntry(1, "Monitor 2 — 2560×1440", 2560, 1440, false)], -1, true));
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        var picker = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.ComboBox>().Single(c => c.Name == "MonitorPicker");
        Assert.True(picker.IsVisible);
        Assert.DoesNotContain(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.Control>(), c => c.Name == "ControlChip");
        viewer.SelectedMonitorChoice = 2;
        Assert.Equal([1], connection.Selected);
        viewer.DisconnectCommand.Execute(null);
    }

    private sealed class ImmediateUi : Ferry.App.Services.IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    [Fact]
    public void The_phone_asks_for_control_when_user_opts_in()
    {
        using var platform = new FakePlatform();
        var client = Services.MobileComposition.CreateScreenClient(platform, new Services.MobileDialogService(new ImmediateUi()), "Phone", "192.168.1.20", 2122, null, wantControl: true);
        Assert.Contains(ScreenProtocol.FeatureControl, client.Features);
        Assert.Contains(ScreenProtocol.FeatureWindows, client.Features);
    }

    [AvaloniaFact]
    public async Task Portrait_top_bar_ellipsizes_long_window_titles_without_pushing_mute_off_screen()
    {
        using var platform = new FakePlatform();
        var connection = new FakeConnection();
        var app = Ui.Compose(platform, (_, _, _) => connection, new FakeTimeProvider());
        var site = app.Sites.Save("Trading PC", new ConnectionProfile("192.168.1.20", 21, Protocol.Ftp, "ali"), kind: SiteKind.PC);
        app.Sites.UpdateScreen(site.Id, fingerprint: "AB:CD");
        app.SitesPage.Reload();
        var w = Ui.Phone(app); // 412x915 portrait
        app.SitesPage.ViewScreenCommand.Execute(app.SitesPage.Sites.Single());
        var viewer = Assert.IsType<ScreenViewerViewModel>(app.Shell.Overlay);
        await Until(() => viewer.State == ViewerState.Streaming);

        connection.RaiseAudioState(new AudioState(true));
        await Until(() => viewer.HasSound);
        var longWindow = "MetaTrader 5 Terminal — Extremely Long Chart Window Title With Indicators And Workspace Details That Should Never Clip Mute";
        connection.RaiseMonitors(new MonitorList(
            [new MonitorEntry(0, "Monitor 1 — 1920×1080 (main)", 1920, 1080, true)], -1, true)
        {
            SelectedSourceId = "window:555",
            Sources =
            [
                new CaptureSource("monitor:0", CaptureSourceKind.Monitor, "Monitor 1 — 1920×1080 (main)", "", 1920, 1080, MonitorIndex: 0, Primary: true),
                new CaptureSource("window:555", CaptureSourceKind.Window, longWindow, "terminal64", 1280, 720, WindowHandle: 555),
            ],
        });
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();

        var picker = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.ComboBox>().Single(c => c.Name == "MonitorPicker");
        var mute = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.Button>().Single(b => b.Name == "MuteButton");
        Assert.True(picker.IsVisible);
        Assert.True(picker.Bounds.Width <= 136 + 0.5, $"MonitorPicker grew too wide: {picker.Bounds.Width}");
        Assert.True(mute.IsEffectivelyVisible);
        var muteRight = mute.TranslatePoint(new Avalonia.Point(mute.Bounds.Width, 0), w)!.Value.X;
        Assert.True(muteRight <= w.Bounds.Width + 0.5, $"Mute button pushed off-screen in portrait: {muteRight} > {w.Bounds.Width}");
        viewer.DisconnectCommand.Execute(null);
    }
}
