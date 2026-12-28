using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Map;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;

namespace Ferry.Mobile.Tests;

public class HomeTests
{
    private static async Task<MobileComposition> ThreeAsync(FakePlatform platform)
    {
        var app = Ui.Compose(platform, alive: ["192.168.1.20", "192.168.1.77"]);
        app.Sites.Save("Rig", new ConnectionProfile("192.168.1.20", 2121, Protocol.Ftp, "u"), kind: SiteKind.PC);
        app.Sites.Save("PS5", new ConnectionProfile("192.168.1.40", 2121, Protocol.Ftp, "u"), kind: SiteKind.PS5);
        app.Sites.Save("Tablet", new ConnectionProfile("192.168.1.77", 2121, Protocol.Ftp, "u"), kind: SiteKind.Phone);
        app.Sites.Save("Old PC", new ConnectionProfile("192.168.1.99", 2121, Protocol.Ftp, "u"), kind: SiteKind.PC);
        app.SitesPage.Reload();
        await Until(() => app.HomePage.Presence.IsActive);
        await app.HomePage.Presence.CheckNowAsync();
        await Until(() => { app.HomePage.Presence.CheckNowAsync(); return app.HomePage.Connected.Count == 2; });
        return app;
    }

    private static async Task Until(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, "timed out");
            await Task.Delay(5, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Border Row(Visual w, string name) =>
        w.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("device") && Ui.Texts(b).Contains(name));

    private static void TapAt(Window w, Visual on, Point at)
    {
        var p = on.TranslatePoint(at, w)!.Value;
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Home_is_first_with_the_map_on_top_and_the_devices_below()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        Assert.Equal(MobileTab.Home, app.Shell.Tab);
        var view = w.GetVisualDescendants().OfType<HomeView>().Single();
        var map = view.GetVisualDescendants().OfType<FerryMapControl>().Single();
        Assert.InRange(map.Bounds.Height / w.Height, 0.38, 0.42);
        Assert.Equal(412, map.Bounds.Width, 0.5);
        Assert.True(map.FitWidthMode);
        Assert.False(map.ShowNames);
        Assert.Equal(20, map.FrameRate);
        Assert.Contains(map.Scene.Ports, p => p is { IsThisDevice: true, Place: "Labuan" });
        Assert.Equal(["Rig", "Tablet"], app.HomePage.Connected.Select(d => d.Name));
        Assert.Equal(["Old PC", "PS5"], app.HomePage.NotConnected.Select(d => d.Name));
        foreach (var name in new[] { "Rig", "Tablet", "Old PC", "PS5" }) Assert.True(Row(w, name).Bounds.Height >= 64, name);
        Assert.Contains("Not connected", Ui.Texts(view));
        Assert.Contains("+ Add site", Ui.ButtonTexts(view));
        Assert.Contains("+ Add PS5", Ui.ButtonTexts(view));
        Assert.Contains("Screen", Ui.ButtonTexts(Row(w, "Rig")));
        Assert.DoesNotContain("Screen", Ui.ButtonTexts(Row(w, "PS5")));
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_row_opens_files_and_its_buttons_do_their_own_job()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        var row = Row(w, "Rig");
        var more = Ui.Buttons(row).Single(b => b.Content as string == "⋮");
        TapAt(w, more, new Point(more.Bounds.Width / 2, more.Bounds.Height / 2));
        Assert.Equal(MobileTab.Home, app.Shell.Tab); // the menu, not the files
        more.Flyout!.Hide();
        Dispatcher.UIThread.RunJobs();
        TapAt(w, row, new Point(100, row.Bounds.Height / 2));
        Assert.Equal(MobileTab.Files, app.Shell.Tab);
        w.Close();
    }

    [AvaloniaFact]
    public async Task The_screen_button_opens_the_viewer_and_the_map_rests()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        var screen = Ui.Buttons(Row(w, "Rig")).Single(b => b.Content as string == "Screen");
        Assert.True(app.HomePage.IsActive);
        TapAt(w, screen, new Point(10, 10));
        Assert.IsType<Ferry.App.ViewModels.ScreenViewerViewModel>(app.Shell.Overlay);
        Assert.Equal(MobileTab.Home, app.Shell.Tab);
        Assert.False(app.HomePage.IsActive);
        Assert.True(app.Shell.HandleBack());
        Assert.True(app.HomePage.IsActive);
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_tap_opens_the_map_full_screen_and_back_leaves_step_by_step()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        var button = w.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MapButton");
        TapAt(w, button, new Point(200, 150));
        Assert.True(app.HomePage.IsMapOpen);
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var full = w.GetVisualDescendants().OfType<MapFullView>().Single();
        var map = full.GetVisualDescendants().OfType<FerryMapControl>().Single();
        Assert.True(map.ShowNames);
        Assert.Equal(915, map.Bounds.Height, 0.5);
        Assert.True(map.Bounds.Width > 1500); // swipe sideways
        var scroll = full.GetVisualDescendants().OfType<ScrollViewer>().First();
        var home = map.Scene.Ports.Single(p => p.IsThisDevice).At;
        Assert.InRange(home.X * map.View.Scale - scroll.Offset.X, 0, 412); // starts at this phone

        app.HomePage.Edit.EditCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Done", Ui.ButtonTexts(full));
        app.HomePage.Edit.MovePort(Guid.Empty, new MapPoint(100, 100));
        Assert.True(app.Shell.HandleBack()); // out of editing, nothing kept
        Assert.False(app.HomePage.Edit.IsEditing);
        Assert.Equal(home, app.HomePage.Map.Scene.Ports.Single(p => p.IsThisDevice).At);
        Assert.True(app.HomePage.IsMapOpen);
        Assert.True(app.Shell.HandleBack());
        Assert.False(app.HomePage.IsMapOpen);
        app.Shell.Tab = MobileTab.Settings;
        Assert.True(app.Shell.HandleBack());
        Assert.Equal(MobileTab.Home, app.Shell.Tab);
        Assert.False(app.Shell.HandleBack()); // Android leaves the app
        w.Close();
    }

    private static void Turn(Window w, bool wide)
    {
        (w.Width, w.Height) = wide ? (915, 412) : (412, 915);
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static string[] WindowCalls(FakePlatform p) => [.. p.Calls.Where(c => c.StartsWith("orientation:") || c.StartsWith("fullscreen:"))];

    private static void Picture(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("FERRY_FLEET_SCENE") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()!.Save(Path.Combine(dir, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public async Task Sideways_Home_is_the_full_map_and_upright_it_is_Home_again()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        Assert.Equal(["orientation:User"], WindowCalls(platform));
        Turn(w, wide: true);
        Assert.True(app.HomePage.IsMapOpen);
        Assert.Equal(["orientation:User", "orientation:Sensor", "fullscreen:True"], WindowCalls(platform));
        var map = w.GetVisualDescendants().OfType<MapFullView>().Single().GetVisualDescendants().OfType<FerryMapControl>().Single();
        Assert.Equal(915, map.Bounds.Width, 0.5); // nothing to swipe
        foreach (var slot in MapLayout.Slots) // every port is in sight
        {
            Assert.InRange(slot.At.X * map.View.Scale + map.View.OffsetX, 0, 915);
            Assert.InRange(slot.At.Y * map.View.Scale + map.View.OffsetY, 0, 412);
        }
        Assert.True(app.HomePage.Presence.IsActive); // still watched
        Picture(w, "phone-wide.png");
        Turn(w, wide: false);
        Assert.False(app.HomePage.IsMapOpen);
        Assert.Equal(["orientation:User", "fullscreen:False"], WindowCalls(platform)[^2..]);

        Turn(w, wide: true);
        app.HomePage.CloseMapCommand.Execute(null); // the devices, still sideways
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.False(app.HomePage.IsMapOpen);
        var row = Row(w, "Rig");
        Assert.True(row.TranslatePoint(default, w)!.Value.X > 450, "the list is beside the map");
        Picture(w, "home-wide.png");
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_map_opened_with_a_tap_or_being_edited_stays_when_the_phone_turns()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        app.HomePage.OpenMapCommand.Execute(null);
        Turn(w, wide: true);
        Turn(w, wide: false);
        Assert.True(app.HomePage.IsMapOpen);
        app.HomePage.CloseMapCommand.Execute(null);
        Turn(w, wide: true);
        app.HomePage.Edit.EditCommand.Execute(null);
        Turn(w, wide: false);
        Assert.True(app.HomePage.IsMapOpen);
        Assert.True(app.HomePage.Edit.IsEditing);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Other_tabs_stay_portrait_and_a_turn_there_opens_no_map()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        app.Shell.Tab = MobileTab.Files;
        Assert.Equal("orientation:Portrait", WindowCalls(platform)[^1]);
        Turn(w, wide: true);
        Assert.False(app.HomePage.IsMapOpen);
        app.Shell.Tab = MobileTab.Home;
        Assert.Equal("orientation:User", WindowCalls(platform)[^1]);
        w.Close();
    }

    [AvaloniaFact]
    public async Task In_the_background_or_on_another_tab_nothing_is_checked_or_drawn()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        var map = w.GetVisualDescendants().OfType<FerryMapControl>().Single();
        Assert.True(app.HomePage.Presence.IsActive);
        Assert.True(map.IsVisible);
        app.Shell.OnBackgrounded();
        Assert.False(app.HomePage.Presence.IsActive);
        Assert.False(map.IsVisible);
        app.Shell.OnForegrounded();
        Assert.True(app.HomePage.Presence.IsActive);
        Assert.True(map.IsVisible);
        app.Shell.Tab = MobileTab.Queue;
        Assert.False(app.HomePage.Presence.IsActive);
        w.Close();
    }

    [AvaloniaFact]
    public async Task The_progress_bar_stays_in_its_row_text()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var w = Ui.Phone(app);
        app.HomePage.Devices.Single(d => d.Name == "Rig").Activity = new Ferry.App.ViewModels.DeviceActivity(1, 0, 0, 1000, 0.64, "Sending a.zip");
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        var bar = Row(w, "Rig").GetVisualDescendants().OfType<ProgressBar>().Single();
        var column = (Control)bar.GetVisualParent()!;
        Assert.True(bar.IsVisible);
        Assert.InRange(bar.Bounds.Left, 0, column.Bounds.Width);
        Assert.InRange(bar.Bounds.Right, 0, column.Bounds.Width);
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_last_seen_screen_replaces_the_drawing()
    {
        using var platform = new FakePlatform();
        var app = await ThreeAsync(platform);
        var id = app.HomePage.Devices.Single(d => d.Name == "Rig").Row.Site.Id;
        app.LastScreens.Put(id, new Ferry.Screen.Viewer.DecodedFrame(0, 64, 36, new byte[64 * 36 * 4]));
        Assert.True(app.HomePage.Devices.Single(d => d.Name == "Rig").HasPicture);
        Assert.Equal(1, app.HomePage.Devices.Count(d => d.HasPicture));
    }
}
