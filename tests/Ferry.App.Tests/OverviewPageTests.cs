using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Views;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

public class OverviewPageTests
{
    private static MainWindow Show(OverviewViewModelTests.World w, double width = 1280, double height = 800)
    {
        var window = new MainWindow { DataContext = w.Main, Width = width, Height = height };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static IEnumerable<string> Texts(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "");

    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    [AvaloniaFact]
    public void Overview_shows_this_pc_and_the_saved_devices()
    {
        using var w = new OverviewViewModelTests.World(OverviewViewModelTests.SeedThree);
        var window = Show(w);
        var page = window.GetVisualDescendants().OfType<OverviewPage>().Single();
        var texts = Texts(page).ToList();
        Assert.Contains("Calm", texts);
        Assert.Contains("RIG-4090", texts);
        Assert.Contains("Server off", texts);
        Assert.DoesNotContain("PS5", texts); // nothing answers: only this PC is in the row
        Named<Button>(page, "NotConnectedButton").Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        texts = Texts(page).ToList();
        foreach (var name in new[] { "Rig", "PS5", "Phone" }) Assert.Contains(name, texts);
        Assert.Contains("AI helpers are off", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void With_no_devices_it_offers_to_add_one()
    {
        using var w = new OverviewViewModelTests.World();
        var window = Show(w);
        var page = window.GetVisualDescendants().OfType<OverviewPage>().Single();
        Assert.Contains("No devices yet", Texts(page));
        Assert.False(Named<ItemsControl>(page, "DevicesList").IsEffectivelyVisible);
        window.Close();
    }

    private static async Task<MainWindow> ShowAlive(OverviewViewModelTests.World w, double width = 1280, double height = 800)
    {
        foreach (var s in w.Store.Sites) w.Alive.Add(s.ProfileWithoutSecret.Host);
        await w.Overview.DevicePresence.CheckNowAsync();
        return Show(w, width, height);
    }

    [AvaloniaFact]
    public async Task Every_device_has_a_port_button_and_the_connected_ones_a_card_on_the_map()
    {
        using var w = new OverviewViewModelTests.World(OverviewViewModelTests.SeedThree);
        var window = await ShowAlive(w);
        var overlay = Named<Canvas>(window, "Overlay");
        var ports = overlay.Children.OfType<Button>().Where(b => b.Classes.Contains("port")).ToList();
        Assert.Equal(["Phone, Labuan, connected", "PS5, Kuching, not connected", "Rig, Kota Kinabalu, connected", "RIG-4090, Kuantan, this PC"],
            ports.Select(b => Avalonia.Automation.AutomationProperties.GetName(b)!).Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(ports, b => Assert.True(b.IsTabStop && b.Focusable));
        var chips = overlay.Children.OfType<Button>().Where(b => b.Classes.Contains("chip")).ToList();
        Assert.Equal(3, chips.Count);
        for (var i = 0; i < chips.Count; i++)
            for (var j = i + 1; j < chips.Count; j++) Assert.False(chips[i].Bounds.Intersects(chips[j].Bounds));
        var area = new Rect(overlay.Bounds.Size);
        Assert.All(chips, c => Assert.True(area.Contains(c.Bounds)));
        var view = Named<Ferry.App.Map.FerryMapControl>(window, "MapView").View;
        var klcc = new Rect(134 * view.Scale + view.OffsetX, 312 * view.Scale + view.OffsetY, 24 * view.Scale, 32 * view.Scale);
        Assert.All(chips, c => Assert.False(c.Bounds.Intersects(klcc)));
        chips.Single(c => c.Content is Ferry.App.ViewModels.DeviceCardViewModel { Name: "Rig" }).Command!.Execute(null);
        Assert.Equal("192.168.1.31", Assert.Single(w.Viewed).Host);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(1272, 800), InlineData(1920, 1040), InlineData(2560, 1392)]
    public async Task Cards_stay_in_Malaysia_or_at_sea_and_off_the_place_names(double width, double height)
    {
        using var w = new OverviewViewModelTests.World(s =>
        {
            for (var i = 1; i <= 6; i++) s.Save($"PC {i}", new ConnectionProfile($"192.168.1.{30 + i}", 2121, Protocol.Ftp, "ali"), kind: SiteKind.PC);
        });
        var window = await ShowAlive(w, width, height);
        var chips = Named<Canvas>(window, "Overlay").Children.OfType<Button>().Where(b => b.Classes.Contains("chip")).ToList();
        Assert.Equal(5, chips.Count);
        var view = Named<Ferry.App.Map.FerryMapControl>(window, "MapView").View;
        // Spots in Kalimantan and Sumatra
        foreach (var (lon, lat) in new[] { (109.33, -0.03), (113.0, 0.5), (115.5, 1.0), (117.0, 0.5), (117.0, 3.3), (100.0, 2.0), (101.45, 0.5) })
        {
            var town = new Point((36 + (lon - 99.4) * 49.5) * view.Scale + view.OffsetX, (130 + (7.5 - lat) * 49.5) * view.Scale + view.OffsetY);
            Assert.All(chips, c => Assert.False(c.Bounds.Contains(town)));
        }
        foreach (var abroad in Ferry.App.Map.MapLayout.Abroad)
        {
            var r = new Rect(abroad.X * view.Scale + view.OffsetX, abroad.Y * view.Scale + view.OffsetY, abroad.Width * view.Scale, abroad.Height * view.Scale);
            Assert.All(chips, c => Assert.False(c.Bounds.Intersects(r), $"{c.Bounds} is abroad"));
        }
        foreach (var place in Ferry.App.Map.MapLayout.Places)
            Assert.All(chips, c => Assert.False(c.Bounds.Intersects(Ferry.App.Map.FerryMapControl.PlaceBox(place, view)), $"a card covers {place.Name}"));
        if (Environment.GetEnvironmentVariable("FERRY_SCREENSHOTS") is { Length: > 0 } dir)
            window.CaptureRenderedFrame()?.Save(System.IO.Path.Combine(dir, $"six-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        window.Close();
    }

    [AvaloniaFact]
    public void Devices_are_checked_only_while_the_page_is_in_sight()
    {
        using var w = new OverviewViewModelTests.World(OverviewViewModelTests.SeedThree);
        Assert.False(w.Overview.DevicePresence.IsActive);
        var window = Show(w);
        Assert.True(w.Overview.DevicePresence.IsActive);
        window.WindowState = WindowState.Minimized;
        Assert.False(w.Overview.DevicePresence.IsActive);
        window.WindowState = WindowState.Normal;
        Assert.True(w.Overview.DevicePresence.IsActive);
        w.Main.Go("settings");
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.Overview.DevicePresence.IsActive);
        window.Close();
        Assert.False(w.Overview.DevicePresence.IsActive);
    }

    [AvaloniaFact]
    public async Task A_narrow_window_has_a_small_map_and_a_list()
    {
        using var w = new OverviewViewModelTests.World(OverviewViewModelTests.SeedThree);
        var window = await ShowAlive(w, 900, 560);
        var map = window.GetVisualDescendants().OfType<Ferry.App.Map.FerryMapControl>().Single();
        Assert.True(map.FitWidthMode);
        Assert.Equal(OverviewPage.NarrowMapHeight, map.Bounds.Height);
        var add = Named<Button>(window, "AddButton");
        var addArea = new Rect(add.TranslatePoint(default, map)!.Value, add.Bounds.Size);
        Assert.All(Named<Canvas>(window, "Overlay").Children.OfType<Button>(), p => Assert.False(p.Bounds.Intersects(addArea)));
        Assert.DoesNotContain(Named<Canvas>(window, "Overlay").Children.OfType<Button>(), b => b.Classes.Contains("chip"));
        var tiles = window.GetVisualDescendants().OfType<DeviceTile>().ToList();
        Assert.Equal(2, tiles.Count);
        Assert.True(tiles[1].TranslatePoint(default, window)!.Value.Y > tiles[0].TranslatePoint(default, window)!.Value.Y);
        window.Width = 1280;
        Dispatcher.UIThread.RunJobs();
        Assert.False(map.FitWidthMode);
        Assert.Equal(250, window.GetVisualDescendants().OfType<DeviceTile>().First().Bounds.Width);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Edit_map_moves_ports_with_keys_and_mouse_and_cancel_puts_them_back()
    {
        using var w = new OverviewViewModelTests.World(OverviewViewModelTests.SeedThree);
        var window = await ShowAlive(w);
        var layer = window.GetVisualDescendants().OfType<Ferry.App.Map.MapEditLayer>().Single();
        Named<Button>(window, "EditMapButton").Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(layer.IsVisible);
        Assert.True(Named<Button>(window, "DoneButton").IsEffectivelyVisible);
        Assert.True(Named<Button>(window, "CancelButton").IsEffectivelyVisible);
        Assert.False(Named<StackPanel>(window, "MapButtons").IsVisible);
        Assert.False(w.Overview.CanSend); // no drop-to-send while editing
        Assert.Equal(4, layer.Children.Count); // this PC and three devices

        var id = w.Card("Rig").Site.Id;
        Button Handle() => layer.Children.OfType<Button>().Single(b => Equals(b.Tag, id));
        Ferry.App.Map.MapPoint At() => w.Overview.Map.Scene.Ports.Single(p => p.Id == id).At;
        var start = At();
        Assert.True(Handle().Focus());
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowRight, Avalonia.Input.RawInputModifiers.None);
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowDown, Avalonia.Input.RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(start.X + 8, At().X, 3);
        Assert.Equal(start.Y + 8, At().Y, 3);
        Assert.True(Handle().IsFocused); // ready for the next key

        Point Middle() => Handle().TranslatePoint(new Point(Ferry.App.Map.MapEditLayer.Handle / 2, Ferry.App.Map.MapEditLayer.Handle / 2), window)!.Value;
        var from = Middle();
        window.MouseDown(from, Avalonia.Input.MouseButton.Left);
        window.MouseMove(from + new Vector(-60, 40), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        window.MouseMove(from + new Vector(-120, 80), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        window.MouseUp(from + new Vector(-120, 80), Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(from.X - 120, Middle().X, 1);
        Assert.Equal(from.Y + 80, Middle().Y, 1);
        Assert.Empty(w.Viewed); // a drag is not a click on the port
        // Far outside: it stops at the edge.
        window.MouseDown(Middle(), Avalonia.Input.MouseButton.Left);
        window.MouseMove(new Point(5000, 5000), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        window.MouseUp(new Point(5000, 5000), Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(At().X, 0, Ferry.App.Map.MapLayout.Width);
        Assert.InRange(At().Y, 0, Ferry.App.Map.MapLayout.Height);

        Named<Button>(window, "CancelButton").Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(start, At());
        Assert.False(layer.IsVisible);
        Assert.True(Named<StackPanel>(window, "MapButtons").IsVisible);
        Assert.True(w.Overview.CanSend);

        Named<Button>(window, "EditMapButton").Command!.Execute(null);
        w.Overview.Edit!.MovePort(id, new(530, 310));
        await w.Overview.Edit.DoneCommand.ExecuteAsync(null);
        Assert.Equal(new(0.5, 0.5), new Ferry.App.Services.OverviewMapStore(new Ferry.App.Services.AppPaths(w.Dir.Path)).PortAt(id));
        Assert.Equal("", w.Overview.Map.Scene.Ports.Single(p => p.Id == id).Place);
        window.Close();
    }

    /// <summary>A file as the system hands it over in a drag (Avalonia's own type; the interface can't be implemented).</summary>
    private static Avalonia.Platform.Storage.IStorageItem DroppedFile(string path) =>
        (Avalonia.Platform.Storage.IStorageItem)Activator.CreateInstance(
            typeof(Avalonia.Platform.Storage.IStorageItem).Assembly.GetType("Avalonia.Platform.Storage.FileIO.BclStorageFile", throwOnError: true)!,
            new FileInfo(path))!;

    [AvaloniaFact]
    public async Task Files_dropped_on_a_port_or_a_tile_go_to_that_device_and_the_sea_takes_nothing()
    {
        using var w = new OverviewViewModelTests.World(OverviewViewModelTests.SeedThree);
        var window = await ShowAlive(w);
        var data = new Avalonia.Input.DataTransfer();
        foreach (var f in new[] { @"C:\x\1.txt", @"C:\x\2.txt", @"C:\x\3.txt" }) data.Add(Avalonia.Input.DataTransferItem.CreateFile(DroppedFile(f)));
        Point Middle(Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window)!.Value;
        void Drag(Point at, Avalonia.Input.Raw.RawDragEventType what)
        {
            window.DragDrop(at, what, data, Avalonia.Input.DragDropEffects.Copy, Avalonia.Input.RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
        var hint = Named<Border>(window, "DropHint");
        Button Port() => Named<Canvas>(window, "Overlay").Children.OfType<Button>().Single(b => b.Classes.Contains("port") && b.Tag == w.Card("Phone"));
        var sea = Named<Canvas>(window, "Overlay").TranslatePoint(new Point(500, 250), window)!.Value;

        Drag(sea, Avalonia.Input.Raw.RawDragEventType.DragEnter);
        Assert.False(hint.IsVisible);
        Drag(Middle(Port()), Avalonia.Input.Raw.RawDragEventType.DragOver);
        Assert.True(hint.IsVisible);
        Assert.Equal("Send 3 files to Phone", Named<TextBlock>(window, "DropText").Text);
        Assert.Contains("drop", Port().Classes);
        Drag(Middle(Port()), Avalonia.Input.Raw.RawDragEventType.Drop);
        var sent = Assert.Single(w.Sent);
        Assert.Equal(w.Card("Phone").Site.Id, sent.Site);
        Assert.Equal([@"C:\x\1.txt", @"C:\x\2.txt", @"C:\x\3.txt"], sent.Paths);
        Assert.False(hint.IsVisible);
        Assert.DoesNotContain("drop", Port().Classes);

        Drag(sea, Avalonia.Input.Raw.RawDragEventType.DragEnter);
        Drag(sea, Avalonia.Input.Raw.RawDragEventType.Drop);
        Assert.Single(w.Sent);

        w.SendAnswer = new(false, "Rig is not answering. Start its Ferry server and try again.", 0);
        var tile = window.GetVisualDescendants().OfType<DeviceTile>().Single(t => t.DataContext == w.Card("Rig"));
        Drag(Middle(tile), Avalonia.Input.Raw.RawDragEventType.DragEnter);
        Drag(Middle(tile), Avalonia.Input.Raw.RawDragEventType.Drop);
        Assert.Equal(w.Card("Rig").Site.Id, w.Sent[1].Site);
        Assert.Equal("Rig is not answering. Start its Ferry server and try again.", Named<TextBlock>(window, "NoticeText").Text);
        Assert.True(Named<Border>(window, "NoticeBar").IsEffectivelyVisible);
        window.Close();
    }

    /// <summary>Opens a tile's ▾ menu and gives its content.</summary>
    private static StackPanel OpenMenu(Control page, string device)
    {
        var tile = page.GetVisualDescendants().OfType<DeviceTile>().Single(t => ((Ferry.App.ViewModels.DeviceCardViewModel)t.DataContext!).Name == device);
        var more = Named<Button>(tile, "MoreButton");
        more.Flyout!.ShowAt(more);
        Dispatcher.UIThread.RunJobs();
        return (StackPanel)((Flyout)more.Flyout).Content!;
    }

    [AvaloniaFact]
    public async Task The_menu_keeps_everything_the_old_cards_had()
    {
        using var w = new OverviewViewModelTests.World(OverviewViewModelTests.SeedThree);
        w.Launcher.Installed[Ferry.App.Services.LaunchApp.Moonlight] = @"C:\Apps\Moonlight.exe";
        w.Launcher.Installed[Ferry.App.Services.LaunchApp.RustDesk] = @"C:\Apps\RustDesk.exe";
        w.Launcher.Installed[Ferry.App.Services.LaunchApp.ChiakiNg] = @"C:\Apps\chiaki.exe";
        w.Launcher.Installed[Ferry.App.Services.LaunchApp.PxPlay] = @"C:\Apps\PXPlay.exe";
        w.Overview.Refresh();
        w.Overview.ShowNotConnected = true;
        var window = await ShowAlive(w);
        Button In(Control menu, string text) => menu.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text && b.IsEffectivelyVisible);
        var rig = OpenMenu(window, "Rig");
        In(rig, "Play").Command!.Execute(In(rig, "Play").CommandParameter);
        In(rig, "RustDesk").Command!.Execute(In(rig, "RustDesk").CommandParameter);
        Assert.Equal([@"C:\Apps\Moonlight.exe", @"C:\Apps\RustDesk.exe"], w.Launcher.Launched);
        Assert.NotNull(In(rig, "Edit device").Command);
        var ps5 = OpenMenu(window, "PS5");
        In(ps5, "PXPlay").Command!.Execute(null);
        Assert.Equal(Ferry.App.Services.Ps5Launcher.PxPlay, w.Settings.Ps5PlayApp);
        window.Close();
    }

    [AvaloniaFact]
    public void Overview_fits_the_minimum_window()
    {
        using var w = new OverviewViewModelTests.World(s =>
        {
            OverviewViewModelTests.SeedThree(s);
            s.Save(new string('W', 60), new ConnectionProfile("192.168.1.99", 2121, Protocol.Ftp, "u"));
        });
        w.Overview.ShowNotConnected = true;
        var window = Show(w, 900, 560);
        var page = window.GetVisualDescendants().OfType<OverviewPage>().Single();
        var pageRight = page.Bounds.Width;
        foreach (var b in page.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
        {
            Assert.True(b.Bounds.Width + 0.5 >= b.DesiredSize.Width, $"'{b.Content}' is squeezed");
            var right = b.TranslatePoint(new Point(b.Bounds.Width, 0), page)!.Value.X;
            Assert.True(right <= pageRight + 0.5, $"'{b.Content}' runs off the page ({right} > {pageRight})");
        }
        var longName = page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == new string('W', 60));
        Assert.Equal(TextTrimming.CharacterEllipsis, longName.TextTrimming);
        Assert.True(longName.TranslatePoint(new Point(longName.Bounds.Width, 0), page)!.Value.X <= pageRight + 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void Ps5_push_card_fits_the_minimum_window()
    {
        string? staged = null;
        using var w = new OverviewViewModelTests.World(s =>
        {
            OverviewViewModelTests.SeedThree(s);
            var ps5 = s.Sites.Single(x => x.Kind == SiteKind.PS5);
            var folder = Path.Combine(Path.GetTempPath(), "ferry-app-" + Guid.NewGuid().ToString("N"), "PS5");
            Directory.CreateDirectory(folder);
            staged = Path.Combine(folder, "a-very-long-game-name-that-will-not-fit-the-card-CUSA00000-v1.02.pkg");
            File.WriteAllBytes(staged, new byte[100]);
            s.UpdatePush(ps5.Id, folder, "/data/ferry", enabled: false, verifyReadBack: false); // off: no network
        }, withPush: true);
        try
        {
            w.Push!.OnServerWrite(new Ferry.Core.Server.FileWriteEvent(staged!, Ferry.Core.Server.FileWriteStage.Incomplete));
            w.Overview.Refresh();
            w.Overview.ShowNotConnected = true;
            var window = Show(w, 900, 560);
            var page = window.GetVisualDescendants().OfType<OverviewPage>().Single();
            Assert.Contains("Push off", Texts(page)); // on the tile itself
            var menu = OpenMenu(page, "PS5");
            var panel = menu.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PushPanel" && b.IsEffectivelyVisible);
            Assert.Contains("Push off", Texts(panel));
            Assert.Contains(panel.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Push anyway" && b.IsEffectivelyVisible);
            foreach (var c in panel.GetVisualDescendants().OfType<Control>().Where(c => c is Button or CheckBox && c.IsEffectivelyVisible))
            {
                var label = (c as ContentControl)?.Content;
                Assert.True(c.Bounds.Width + 0.5 >= c.DesiredSize.Width, $"'{label}' is squeezed");
                Assert.True(c.TranslatePoint(new Point(c.Bounds.Width, 0), menu)!.Value.X <= menu.Bounds.Width + 0.5, $"'{label}' runs off the menu");
            }
            window.Close();
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(staged!))!, true);
        }
    }

    [AvaloniaFact]
    public void Sidebar_shows_network_server_and_version()
    {
        using var w = new OverviewViewModelTests.World();
        var window = Show(w);
        Assert.Equal("Tailscale 100.101.102.103", Named<TextBlock>(window, "SidebarNetwork").Text);
        Assert.Equal("Server off", Named<TextBlock>(window, "SidebarServer").Text);
        Assert.StartsWith("v", Named<TextBlock>(window, "SidebarVersion").Text);
        window.Close();
    }
}
