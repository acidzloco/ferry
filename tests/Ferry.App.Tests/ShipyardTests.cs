using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Themes;

namespace Ferry.App.Tests;

public class ShipyardTests
{
    private sealed class ShipyardWorld : IDisposable
    {
        private readonly bool _ownsDir;
        public TempDir? OwnedDir { get; }
        public string Root { get; }
        public AppSettings Settings { get; } = new();
        public SiteStore Sites { get; }
        public OverviewMapStore MapStore { get; }
        public ManualTicker Ticker { get; } = new();
        public MainViewModel Main { get; }
        public OverviewViewModel Overview => Main.Overview!;
        public ShipyardViewModel Shipyard => Main.Shipyard!;

        public ShipyardWorld(string? existingRoot = null, Action<SiteStore>? seed = null)
        {
            if (existingRoot == null)
            {
                OwnedDir = new TempDir();
                Root = OwnedDir.Path;
                _ownsDir = true;
            }
            else
            {
                Root = existingRoot;
                _ownsDir = false;
            }

            var paths = new AppPaths(Root);
            Sites = new SiteStore(paths.Sites, new InMemorySecretStore());
            seed?.Invoke(Sites);
            var users = new UserStore(paths.Users);
            var dialogs = new FakeDialogs();
            var ui = new RecordingDispatcher();
            MapStore = new OverviewMapStore(paths);

            Main = new MainViewModel(
                new BrowseViewModel(Sites, dialogs, new ManualTicker(), () => Settings),
                new ServerViewModel(paths, () => Settings, _ => { }, users, ui, dialogs),
                new SitesViewModel(Sites, dialogs),
                new SettingsViewModel(() => Settings, _ => { }, _ => { }),
                new RemoteScreenViewModel(paths, () => Settings, _ => { }, users, ui, dialogs, NullLog.Instance,
                    () => new FakeScreenSource(), () => ["Monitor 1 — 1920×1080"]),
                overview: m => new OverviewViewModel(m, NoAppLauncher.Instance, ScreenshotTests.DemoMachine,
                    settings: () => Settings, save: _ => { }, ticker: Ticker,
                    probe: (_, _, _) => Task.FromResult(false),
                    mapStore: MapStore, dialogs: dialogs));
        }

        public void Dispose()
        {
            if (_ownsDir) OwnedDir?.Dispose();
        }
    }

    private static void SeedDemoSites(SiteStore store)
    {
        store.Save("Rig 4090", new ConnectionProfile("192.168.1.30", 2121, Protocol.Ftp, "crew"), kind: SiteKind.PC);
        store.Save("PS5", new ConnectionProfile("192.168.1.40", 2121, Protocol.Ftp, "", MaxConnections: 1), kind: SiteKind.PS5);
        store.Save("Phone", new ConnectionProfile("192.168.1.50", 2221, Protocol.Sftp, "crew"), kind: SiteKind.Phone);
    }

    private static void Settle()
    {
        for (var i = 0; i < 30; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static byte[] RenderBytes(Window w)
    {
        Settle();
        using var frame = w.CaptureRenderedFrame()!;
        using var ms = new MemoryStream();
        frame.Save(ms, PngBitmapEncoderOptions.Default);
        return ms.ToArray();
    }

    [AvaloniaFact]
    public void Gallery_lists_all_24_ships_from_active_theme_and_renders_in_dark_and_light()
    {
        using var w = new ShipyardWorld(seed: SeedDemoSites);
        var theme = w.Overview.Map.Theme;

        Assert.Equal(24, w.Shipyard.Ships.Count);
        Assert.Equal(theme.Manifest.Ships.Select(s => s.Label), w.Shipyard.Ships.Select(s => s.Label));
        Assert.Equal(4, w.Shipyard.Devices.Count);
        Assert.True(w.Shipyard.Devices[0].IsThisPc);

        var app = Application.Current!;
        var originalTheme = app.RequestedThemeVariant;
        try
        {
            w.Main.Go("shipyard");
            app.RequestedThemeVariant = ThemeVariant.Dark;
            var darkWindow = new MainWindow { DataContext = w.Main, Width = 1280, Height = 800 };
            darkWindow.Show();
            var darkPng = RenderBytes(darkWindow);
            var previews = darkWindow.GetVisualDescendants().OfType<ShipPreviewControl>().ToList();
            Assert.Equal(24, previews.Count);
            darkWindow.Close();

            app.RequestedThemeVariant = ThemeVariant.Light;
            var lightWindow = new MainWindow { DataContext = w.Main, Width = 1280, Height = 800 };
            lightWindow.Show();
            var lightPng = RenderBytes(lightWindow);
            lightWindow.Close();

            Assert.NotEmpty(darkPng);
            Assert.NotEmpty(lightPng);
            Assert.NotEqual(darkPng, lightPng);
        }
        finally
        {
            app.RequestedThemeVariant = originalTheme;
        }
    }

    [Fact]
    public void Picking_a_ship_updates_map_immediately_for_this_pc_and_saved_devices()
    {
        using var w = new ShipyardWorld(seed: SeedDemoSites);
        var ps5Id = w.Sites.Sites.Single(s => s.Kind == SiteKind.PS5).Id;

        // Default selection is This PC (Guid.Empty), starting at desktop default
        Assert.Equal(Guid.Empty, w.Shipyard.SelectedDevice!.Id);
        Assert.Equal("carrier_ussr", Assert.Single(w.Shipyard.Ships, s => s.IsInUse).Id);
        Assert.False(w.Shipyard.CanUseDefault);

        // Pick a ship for This PC -> map updates immediately
        w.Shipyard.PickShip("pirate_ship");
        Assert.Equal("pirate_ship", w.MapStore.ShipOf(Guid.Empty));
        Assert.Equal("pirate_ship", w.Overview.Map.Scene.Ports.Single(p => p.IsThisDevice).ShipId);
        Assert.Equal("pirate_ship", Assert.Single(w.Shipyard.Ships, s => s.IsInUse).Id);
        Assert.True(w.Shipyard.CanUseDefault);

        // Switch to PS5 -> starts at ps5 default ("rakit_buluh")
        w.Shipyard.SelectDevice(ps5Id);
        Assert.Equal(ps5Id, w.Shipyard.SelectedDevice!.Id);
        Assert.Equal("rakit_buluh", Assert.Single(w.Shipyard.Ships, s => s.IsInUse).Id);
        Assert.False(w.Shipyard.CanUseDefault);

        // Pick a ship for PS5 -> map and Overview device card update immediately
        w.Shipyard.PickShip("naga_laut");
        Assert.Equal("naga_laut", w.MapStore.ShipOf(ps5Id));
        Assert.Equal("naga_laut", w.Overview.Map.Scene.Ports.Single(p => p.Id == ps5Id).ShipId);
        Assert.Equal("Naga Laut", w.Overview.Devices.Single(d => d.Site.Id == ps5Id).ShipLabel);
        Assert.Equal("naga_laut", Assert.Single(w.Shipyard.Ships, s => s.IsInUse).Id);
        Assert.True(w.Shipyard.CanUseDefault);

        // Switching back to This PC still shows its picked ship
        w.Shipyard.SelectDevice(Guid.Empty);
        Assert.Equal("pirate_ship", Assert.Single(w.Shipyard.Ships, s => s.IsInUse).Id);
    }

    [Fact]
    public void Selected_device_survives_external_overview_refresh_and_falls_back_when_removed()
    {
        using var w = new ShipyardWorld(seed: SeedDemoSites);
        var phoneId = w.Sites.Sites.Single(s => s.Kind == SiteKind.Phone).Id;

        w.Shipyard.SelectDevice(phoneId);
        Assert.Equal(phoneId, w.Shipyard.SelectedDevice!.Id);

        // External refresh (e.g. a new device paired or a site changed) clears and rebuilds Overview.Devices
        w.Overview.Refresh();
        Assert.Equal(phoneId, w.Shipyard.SelectedDevice!.Id);

        w.Shipyard.PickShip("speedboat");
        Assert.Equal("speedboat", w.MapStore.ShipOf(phoneId));
        Assert.Equal("speedboat", w.Overview.Map.Scene.Ports.Single(p => p.Id == phoneId).ShipId);
        Assert.Null(w.MapStore.ShipOf(Guid.Empty));
        Assert.Equal("carrier_ussr", w.Overview.Map.Scene.Ports.Single(p => p.IsThisDevice).ShipId);

        // Removing the selected device falls back cleanly to This PC
        w.Sites.Delete(phoneId);
        w.Main.Sites!.Reload();
        Assert.Equal(Guid.Empty, w.Shipyard.SelectedDevice!.Id);
    }

    [Fact]
    public void Picked_ships_survive_a_restart()
    {
        using var dir = new TempDir();
        Guid ps5Id;
        using (var first = new ShipyardWorld(existingRoot: dir.Path, seed: SeedDemoSites))
        {
            ps5Id = first.Sites.Sites.Single(s => s.Kind == SiteKind.PS5).Id;
            first.Shipyard.SelectDevice(Guid.Empty);
            first.Shipyard.PickShip("battleship");
            first.Shipyard.SelectDevice(ps5Id);
            first.Shipyard.PickShip("jong_nusantara");
        }

        // Fresh stores and view models reading from the same folder (simulated restart)
        using var restarted = new ShipyardWorld(existingRoot: dir.Path);
        Assert.Equal("battleship", restarted.MapStore.ShipOf(Guid.Empty));
        Assert.Equal("jong_nusantara", restarted.MapStore.ShipOf(ps5Id));
        Assert.Equal("battleship", restarted.Overview.Map.Scene.Ports.Single(p => p.IsThisDevice).ShipId);
        Assert.Equal("jong_nusantara", restarted.Overview.Map.Scene.Ports.Single(p => p.Id == ps5Id).ShipId);

        restarted.Shipyard.SelectDevice(Guid.Empty);
        Assert.Equal("battleship", Assert.Single(restarted.Shipyard.Ships, s => s.IsInUse).Id);
        restarted.Shipyard.SelectDevice(ps5Id);
        Assert.Equal("jong_nusantara", Assert.Single(restarted.Shipyard.Ships, s => s.IsInUse).Id);
    }

    [Fact]
    public void Default_for_this_kind_reverts_to_theme_choice_and_survives_restart()
    {
        using var dir = new TempDir();
        Guid ps5Id;
        using (var first = new ShipyardWorld(existingRoot: dir.Path, seed: SeedDemoSites))
        {
            ps5Id = first.Sites.Sites.Single(s => s.Kind == SiteKind.PS5).Id;
            first.Shipyard.SelectDevice(Guid.Empty);
            first.Shipyard.PickShip("tanker");
            first.Shipyard.SelectDevice(ps5Id);
            first.Shipyard.PickShip("stealth");

            Assert.Equal("stealth", first.Overview.Map.Scene.Ports.Single(p => p.Id == ps5Id).ShipId);
            Assert.True(first.Shipyard.CanUseDefault);

            // Revert PS5 back to default
            first.Shipyard.UseDefaultCommand.Execute(null);
            Assert.Null(first.MapStore.ShipOf(ps5Id));
            Assert.Equal("rakit_buluh", first.Overview.Map.Scene.Ports.Single(p => p.Id == ps5Id).ShipId);
            Assert.Equal("rakit_buluh", Assert.Single(first.Shipyard.Ships, s => s.IsInUse).Id);
            Assert.False(first.Shipyard.CanUseDefault);

            // Revert This PC back to default
            first.Shipyard.SelectDevice(Guid.Empty);
            first.Shipyard.UseDefaultCommand.Execute(null);
            Assert.Null(first.MapStore.ShipOf(Guid.Empty));
            Assert.Equal("carrier_ussr", first.Overview.Map.Scene.Ports.Single(p => p.IsThisDevice).ShipId);
            Assert.Equal("carrier_ussr", Assert.Single(first.Shipyard.Ships, s => s.IsInUse).Id);
            Assert.False(first.Shipyard.CanUseDefault);
        }

        // After restart both remain at their theme defaults
        using var restarted = new ShipyardWorld(existingRoot: dir.Path);
        Assert.Null(restarted.MapStore.ShipOf(Guid.Empty));
        Assert.Null(restarted.MapStore.ShipOf(ps5Id));
        Assert.Equal("carrier_ussr", restarted.Overview.Map.Scene.Ports.Single(p => p.IsThisDevice).ShipId);
        Assert.Equal("rakit_buluh", restarted.Overview.Map.Scene.Ports.Single(p => p.Id == ps5Id).ShipId);
    }

    [AvaloniaFact]
    public void Theme_without_chosen_ship_falls_back_to_default_with_no_error()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var store = new OverviewMapStore(paths);
        var ps5Id = Guid.NewGuid();
        store.SetShip(Guid.Empty, "missing_flagship");
        store.SetShip(ps5Id, "kapal_hantu"); // absent from the reduced theme below

        var borneo = FleetThemeLoader.LoadEmbedded("borneo");
        var subsetShips = borneo.Manifest.Ships
            .Where(s => s.Id is "ferry" or "speedboat" or "perahu_panjang")
            .ToList();
        var slimTheme = borneo with
        {
            Manifest = borneo.Manifest with
            {
                Name = "Small Theme",
                Ships = subsetShips,
                DefaultsByDeviceKind = new Dictionary<string, string>
                {
                    ["desktop"] = "ferry",
                    ["ps5"] = "perahu_panjang",
                },
            },
        };

        var ps5Site = new Site(ps5Id, "PS5", new ConnectionProfile("192.168.1.40", 2121, Protocol.Ftp, ""), null, null, null) { Kind = SiteKind.PS5 };
        var ticker = new ManualTicker();
        var map = new MapViewModel("FERRY-PC", false, () => [ps5Site], () => [], () => [], _ => Presence.Saved, ticker, store, theme: slimTheme);
        var shipyard = new ShipyardViewModel(store, slimTheme, () =>
        [
            new ShipyardDevice(Guid.Empty, "FERRY-PC", SiteKind.PC, IsThisPc: true),
            new ShipyardDevice(ps5Id, "PS5", SiteKind.PS5),
        ], map.Refresh);

        Assert.Equal(3, shipyard.Ships.Count);

        // This PC falls back to "ferry" without error
        Assert.Equal("ferry", map.Scene.Ports.Single(p => p.IsThisDevice).ShipId);
        Assert.Equal("ferry", Assert.Single(shipyard.Ships, s => s.IsInUse).Id);
        Assert.True(shipyard.HasMissingOverride);
        Assert.True(shipyard.CanUseDefault);

        // PS5 falls back to "perahu_panjang" without error
        shipyard.SelectDevice(ps5Id);
        Assert.Equal("perahu_panjang", map.Scene.Ports.Single(p => p.Id == ps5Id).ShipId);
        Assert.Equal("perahu_panjang", Assert.Single(shipyard.Ships, s => s.IsInUse).Id);
        Assert.True(shipyard.HasMissingOverride);

        // Renders cleanly in a window with no error
        var window = new Window { Content = new ShipyardPage { DataContext = shipyard }, Width = 900, Height = 560 };
        window.Show();
        Assert.NotEmpty(RenderBytes(window));
        window.Close();

        // "Default for this kind" clears the stale missing override cleanly
        shipyard.UseDefaultCommand.Execute(null);
        Assert.Null(store.ShipOf(ps5Id));
        Assert.False(shipyard.HasMissingOverride);
        Assert.False(shipyard.CanUseDefault);
        Assert.Equal("perahu_panjang", Assert.Single(shipyard.Ships, s => s.IsInUse).Id);
    }

    [AvaloniaTheory]
    [InlineData(900, 560, false)]
    [InlineData(1280, 800, true)]
    [InlineData(1920, 1080, true)]
    [InlineData(2560, 1080, true)]
    [InlineData(3840, 2160, true)]
    public void The_ships_grow_with_the_window_and_still_fit(int width, int height, bool allInSight)
    {
        using var world = new ShipyardWorld(seed: SeedDemoSites);
        var w = new MainWindow { DataContext = world.Main, Width = width, Height = height };
        w.Show();
        world.Main.Go("shipyard");
        Settle();
        var picture = w.GetVisualDescendants().OfType<ShipPreviewControl>().First().Bounds;
        Assert.InRange(picture.Height, 74, 150);
        Assert.True(picture.Width / picture.Height < 3.2, $"{width}: {picture.Size}");
        var gallery = w.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "GalleryScroll");
        Assert.Equal(allInSight, gallery.Extent.Height <= gallery.Viewport.Height + 0.5);
        if (Environment.GetEnvironmentVariable("FERRY_SHIPYARD_SHOTS") is { Length: > 0 } dir)
            w.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"yard-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        w.Close();
    }

    [AvaloniaFact]
    public void Many_devices_scroll_and_leave_room_for_the_ships()
    {
        using var world = new ShipyardWorld(seed: store =>
        {
            for (var i = 1; i <= 30; i++)
                store.Save($"Device {i}", new ConnectionProfile($"192.168.1.{i + 20}", 2121, Protocol.Ftp, "crew"), kind: SiteKind.PC);
        });
        var w = new MainWindow { DataContext = world.Main, Width = 900, Height = 560 };
        w.Show();
        world.Main.Go("shipyard");
        Settle();
        var scrolls = w.GetVisualDescendants().OfType<ScrollViewer>().ToList();
        var devices = scrolls.Single(s => s.Name == "DevicesScroll");
        Assert.True(devices.Extent.Height > devices.Viewport.Height);
        Assert.True(scrolls.Single(s => s.Name == "GalleryScroll").Bounds.Height > 240);
        w.Close();
    }

    [AvaloniaFact]
    public void Shipyard_page_fits_900x560_and_button_clicks_change_ship()
    {
        using var world = new ShipyardWorld(seed: SeedDemoSites);
        var w = new MainWindow { DataContext = world.Main, Width = 900, Height = 560 };
        w.Show();
        world.Main.Go("shipyard");
        Settle();

        var host = w.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Name == "PageHost");
        var right = host.Bounds.Width;
        static bool IsInput(Visual v) => v is Button or TextBox or ComboBox or ToggleSwitch or CheckBox;
        var inputs = host.GetVisualDescendants().OfType<Control>()
            .Where(c => IsInput(c) && c.IsEffectivelyVisible && !c.GetVisualAncestors().Any(a => IsInput(a) || a is Avalonia.Controls.Primitives.ScrollBar))
            .Select(c => (Control: c, Rect: new Rect(c.TranslatePoint(new Point(0, 0), host)!.Value, c.Bounds.Size)))
            .ToList();
        static string Label(Control c) => c is ContentControl { Content: string s } ? s : c.Name ?? ToolTip.GetTip(c)?.ToString() ?? c.GetType().Name;

        Assert.True(inputs.Count >= 24, $"Expected device chips + 24 ship buttons, found {inputs.Count}");
        foreach (var (c, r) in inputs)
        {
            Assert.True(r.Right <= right + 0.5, $"shipyard: '{Label(c)}' runs off the page ({r.Right} > {right})");
            var slot = c.Bounds.Width + c.Margin.Left + c.Margin.Right;
            Assert.True(slot + 0.5 >= c.DesiredSize.Width, $"shipyard: '{Label(c)}' is squeezed ({slot} < {c.DesiredSize.Width})");
        }
        for (var i = 0; i < inputs.Count; i++)
            for (var j = i + 1; j < inputs.Count; j++)
            {
                var overlap = inputs[i].Rect.Intersect(inputs[j].Rect);
                Assert.True(overlap.Width < 1 || overlap.Height < 1,
                    $"shipyard: '{Label(inputs[i].Control)}' overlaps '{Label(inputs[j].Control)}'");
            }
        foreach (var t in host.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
        {
            var x = t.TranslatePoint(new Point(0, 0), host)!.Value.X;
            Assert.True(x >= -0.5, $"shipyard: '{t.Text}' starts left of the page");
            Assert.True(t.Bounds.Width >= 1, $"shipyard: '{t.Text}' has no room (squeezed to nothing)");
        }

        // Click a ship card's command via the visual button and verify UI + map update
        var pirateBtn = host.GetVisualDescendants().OfType<Button>()
            .Single(b => b.DataContext is ShipyardShipViewModel { Id: "pirate_ship" });
        pirateBtn.Command!.Execute(pirateBtn.CommandParameter);
        Settle();
        Assert.Equal("pirate_ship", world.Overview.Map.Scene.Ports.Single(p => p.IsThisDevice).ShipId);

        var defaultBtn = host.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "UseDefaultButton");
        Assert.True(defaultBtn.IsEnabled);
        defaultBtn.Command!.Execute(defaultBtn.CommandParameter);
        Settle();
        Assert.Equal("carrier_ussr", world.Overview.Map.Scene.Ports.Single(p => p.IsThisDevice).ShipId);
        Assert.False(defaultBtn.IsEnabled);

        w.Close();
    }

    /// <summary>Renders Dark and Light Shipyard demo screenshots when FERRY_SHIPYARD_SCREENSHOTS points at an output folder.</summary>
    [AvaloniaFact]
    public void Render_shipyard_demo_screenshots()
    {
        var outDir = Environment.GetEnvironmentVariable("FERRY_SHIPYARD_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(outDir)) return;
        Directory.CreateDirectory(outDir);

        using var world = new ShipyardWorld(seed: SeedDemoSites);
        var ps5Id = world.Sites.Sites.Single(s => s.Kind == SiteKind.PS5).Id;
        world.Shipyard.SelectDevice(ps5Id);
        world.Shipyard.PickShip("naga_laut");
        world.Shipyard.SelectDevice(Guid.Empty);
        world.Shipyard.PickShip("jong_nusantara");

        var app = Application.Current!;
        var originalTheme = app.RequestedThemeVariant;
        try
        {
            void Shoot(ThemeVariant variant, string file, int width = 1280, int height = 800)
            {
                app.RequestedThemeVariant = variant;
                world.Main.Go("shipyard");
                var w = new MainWindow { DataContext = world.Main, Width = width, Height = height };
                w.Show();
                Settle();
                w.CaptureRenderedFrame()?.Save(Path.Combine(outDir, file), PngBitmapEncoderOptions.Default);
                w.Close();
            }

            Shoot(ThemeVariant.Dark, "shipyard.png");
            Shoot(ThemeVariant.Light, "shipyard-light.png");
            if (Environment.GetEnvironmentVariable("FERRY_SHIPYARD_FIT_SHOT") == "1")
                Shoot(ThemeVariant.Dark, "shipyard-900.png", 900, 560);
        }
        finally
        {
            app.RequestedThemeVariant = originalTheme;
        }
    }
}
