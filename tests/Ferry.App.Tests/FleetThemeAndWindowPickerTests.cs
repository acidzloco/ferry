using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Map;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;
using Ferry.Themes;

namespace Ferry.App.Tests;

public class FleetThemeAndWindowPickerTests
{
    private static byte[] Shot(Window w)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = w.CaptureRenderedFrame()!;
        using var m = new MemoryStream();
        frame.Save(m, PngBitmapEncoderOptions.Default);
        return m.ToArray();
    }

    [Fact]
    public void Borneo_theme_loads_from_disk_and_embedded_with_all_ships_and_routes()
    {
        var embedded = FleetThemeLoader.LoadEmbedded("borneo");
        Assert.Equal("borneo", embedded.Manifest.Id);
        Assert.Equal(24, embedded.Manifest.Ships.Count);
        Assert.Equal(8, embedded.RouteMap.Routes.Count);

        // Smart defaults by device kind
        Assert.Equal("carrier_ussr", embedded.ResolveShip(null, "desktop").Id);
        Assert.Equal("warship_light", embedded.ResolveShip(null, "phone").Id);
        Assert.Equal("rakit_buluh", embedded.ResolveShip(null, "ps5").Id);
        Assert.Equal("pirate_ship", embedded.ResolveShip(null, "laptop").Id);
        Assert.Equal("ferry", embedded.ResolveShip(null, "tablet").Id);

        // Manual override wins over device kind default
        Assert.Equal("tanker", embedded.ResolveShip("tanker", "phone").Id);
        Assert.Equal("perahu_panjang", embedded.ResolveShip("perahu_panjang", "desktop").Id);

        // Every registered ship picture or SVG is readable
        foreach (var ship in embedded.Manifest.Ships)
        {
            if (ship.Art is { } art)
            {
                Assert.InRange(art.Waterline, 0.4, 0.95);
                Assert.Equal(4, art.Box!.Length);
                Assert.Equal([0x89, 0x50, 0x4E, 0x47], embedded.ReadAssetBytes(ship.Sprite)!.Take(4));
                continue;
            }
            var svg = embedded.ReadAssetText(ship.Sprite);
            Assert.False(string.IsNullOrWhiteSpace(svg), $"Missing SVG for {ship.Id}");
            Assert.Contains("<svg", svg);
        }

        // Normalized canvas coordinate helper
        var (x, y) = LoadedFleetTheme.ToCanvasPoint([0.5, 0.25], 1000, 400);
        Assert.Equal((500, 100), (x, y));

        // Load directly from repo themes/borneo folder too
        var repoThemes = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "themes"));
        if (Directory.Exists(Path.Combine(repoThemes, "borneo")))
        {
            var fromDisk = FleetThemeLoader.Load(repoThemes, "borneo");
            Assert.Equal("Borneo Fleet", fromDisk.Manifest.Name);
            Assert.Equal(24, fromDisk.Manifest.Ships.Count);
        }
    }

    [Fact]
    public void OverviewMapStore_persists_per_device_ship_overrides()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var ps5Id = Guid.NewGuid();
        var pcId = Guid.NewGuid();

        var store = new OverviewMapStore(paths);
        store.SetShip(ps5Id, "rakit_buluh");
        store.SetShip(pcId, "tanker");

        var reloaded = new OverviewMapStore(paths);
        Assert.Equal("rakit_buluh", reloaded.ShipOf(ps5Id));
        Assert.Equal("tanker", reloaded.ShipOf(pcId));
    }

    [AvaloniaFact]
    public void Different_ship_classes_render_distinctly_and_reduced_motion_halts_animation()
    {
        var peer = Guid.NewGuid();
        MapScene SceneWith(string shipId, bool online = true) => new(
            [
                new MapPort(Guid.Empty, "Main PC", "Kuantan", MapLayout.Slots[0].At, DeviceLook.Pc, true, true, false, "carrier_ussr"),
                new MapPort(peer, "PS5", "Kuching", MapLayout.Slots[2].At, DeviceLook.Ps5, online, false, false, shipId),
            ],
            [],
            []);

        var map = new FerryMapControl { Scene = SceneWith("carrier_ussr"), ShowIdleFerry = true, Animate = false };
        var window = new Window { Content = map, Width = 800, Height = 500, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();

        var carrierPng = Shot(window);
        map.Scene = SceneWith("rakit_buluh");
        var rakitPng = Shot(window);
        map.Scene = SceneWith("tanker");
        var tankerPng = Shot(window);
        map.Scene = SceneWith("perahu_panjang");
        var perahuPng = Shot(window);

        Assert.NotEqual(carrierPng, rakitPng);
        Assert.NotEqual(rakitPng, tankerPng);
        Assert.NotEqual(tankerPng, perahuPng);

        // Theme accessibility.reducedMotion disables animation timer even when Animate = true
        var baseTheme = FleetThemeLoader.LoadEmbedded("borneo");
        var reducedTheme = baseTheme with
        {
            Manifest = baseTheme.Manifest with { Accessibility = new FleetAccessibility(ReducedMotion: true, HighContrastOutlines: true) },
        };
        map.Animate = true;
        Assert.True(map.IsRunning);
        map.FleetTheme = reducedTheme;
        Assert.False(map.IsRunning);
        window.Close();
    }

    private sealed class WindowCapableConnection : IScreenConnection
    {
        public string? AcceptedFingerprint => null;
        public event Action<VideoConfig>? ConfigChanged { add { } remove { } }
        public event Action<bool>? PausedChanged { add { } remove { } }
        public event Action<AudioState>? AudioStateChanged { add { } remove { } }
        public event Action<Audio>? AudioReceived { add { } remove { } }
        public event Action<MonitorList>? MonitorsChanged;
        public event Action<ControlState>? ControlChanged { add { } remove { } }
        public MonitorList? Monitors { get; private set; }
        public List<string> SelectedSources { get; } = [];

        public void RaiseMonitors(MonitorList list) { Monitors = list; MonitorsChanged?.Invoke(list); }
        public Task<VideoConfig> ConnectAsync(ScreenCredentials c, IProgress<string>? s, CancellationToken ct) =>
            Task.FromResult(new VideoConfig("h264", 1280, 720, 30, 4_000_000));
        public async IAsyncEnumerable<EncodedFrame> FramesAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            yield break;
        }
        public Task RequestKeyframeAsync(CancellationToken ct) => Task.CompletedTask;
        public Task SelectSourceAsync(string sourceId, CancellationToken ct) { SelectedSources.Add(sourceId); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [AvaloniaFact]
    public async Task Viewer_groups_monitors_before_app_windows_and_never_clips_mute_in_narrow_width()
    {
        var conn = new WindowCapableConnection();
        var vm = new ScreenViewerViewModel(
            new ScreenViewerTarget("Rig", "127.0.0.1", 2122, "AA:BB", null, null),
            _ => conn,
            () => new FakeDecoder(),
            new FakeDialogs(),
            new AvaloniaUiDispatcher(),
            _ => { });
        await vm.StartAsync();

        var longTitle = "Very Long Application Window Title For Visual Studio Code And MetaTrader 5 Charts That Must Ellipsize Cleanly";
        conn.RaiseMonitors(new MonitorList(
            [new MonitorEntry(0, "Monitor 1 — 1920×1080 (main)", 1920, 1080, true)],
            -1,
            true)
        {
            SelectedSourceId = "monitor:all",
            Sources =
            [
                new CaptureSource("monitor:0", CaptureSourceKind.Monitor, "Monitor 1 — 1920×1080 (main)", "", 1920, 1080, MonitorIndex: 0, Primary: true),
                new CaptureSource("window:777", CaptureSourceKind.Window, longTitle, "Code", 1280, 720, WindowHandle: 777),
            ],
        });
        Dispatcher.UIThread.RunJobs();

        // Monitors first, then non-selectable "App windows" header, then app windows
        Assert.Equal(4, vm.SourceChoices.Count);
        Assert.Equal("All monitors", vm.SourceChoices[0].Label);
        Assert.False(vm.SourceChoices[1].IsWindow);
        Assert.True(vm.SourceChoices[2].IsHeader);
        Assert.Equal("App windows", vm.SourceChoices[2].Label);
        Assert.True(vm.SourceChoices[3].IsWindow);

        // Selecting the "App windows" header bounces back cleanly without sending
        vm.SelectedMonitorChoice = 2;
        Assert.Equal(0, vm.SelectedMonitorChoice);
        Assert.Empty(conn.SelectedSources);

        // Selecting the window sends "window:777"
        vm.SelectedMonitorChoice = 3;
        Assert.Equal(["window:777"], conn.SelectedSources);

        // Verify ScreenViewerWindow keeps Mute/Refresh/Disconnect inside bounds with long window title
        var window = new ScreenViewerWindow { DataContext = vm, Width = 640, Height = 400 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.MonitorPicker.MaxWidth <= 200);
        Assert.True(window.MonitorPicker.Bounds.Width <= 200 + 0.5);
        var disconnectRight = window.DisconnectButton.TranslatePoint(new Point(window.DisconnectButton.Bounds.Width, 0), window)!.Value.X;
        Assert.True(disconnectRight <= window.Bounds.Width + 0.5, $"Disconnect pushed off-screen: {disconnectRight} > {window.Bounds.Width}");

        window.Close();
        await vm.DisposeAsync();
    }

    private sealed class FleetShowcaseControl(LoadedFleetTheme theme) : Control
    {
        public override void Render(DrawingContext ctx)
        {
            ctx.FillRectangle(new SolidColorBrush(Color.Parse("#0B1F2E")), new Rect(Bounds.Size));
            var title = new FormattedText("Ferry — Borneo Fleet Roster (24 Ship Classes)",
                System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 22, Brushes.White);
            ctx.DrawText(title, new Point(28, 20));

            var sub = new FormattedText("1 device = 1 ship · rendered live from themes/borneo/ships (MIT)",
                System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default), 13, new SolidColorBrush(Color.Parse("#94A3B8")));
            ctx.DrawText(sub, new Point(28, 50));

            var roleById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["carrier_ussr"] = "Default: Desktop / Host PC",
                ["tanker"] = "Role: 4K Stream / Heavy Backup",
                ["warship_light"] = "Default: Phone",
                ["pirate_ship"] = "Default: Laptop",
                ["ferry"] = "Default: Tablet",
                ["speedboat"] = "Role: Fast LAN Node",
                ["rakit_buluh"] = "Default: PS5 (Borneo Raft)",
                ["perahu_panjang"] = "Default: Other / Borneo Longboat",
            };

            var cardBg = new SolidColorBrush(Color.Parse("#122B3E"));
            var cardBorder = new Pen(new SolidColorBrush(Color.Parse("#2B4C65")), 1.2);
            var halo = new SolidColorBrush(Color.Parse("#0B1F2E"));
            var ink = Brushes.White;
            var meta = new SolidColorBrush(Color.Parse("#94A3B8"));
            var accent = new SolidColorBrush(Color.Parse("#2DD4BF"));

            const int cols = 4;
            const double cardW = 240, cardH = 212, gap = 16, startX = 28, startY = 82;
            for (var i = 0; i < theme.Manifest.Ships.Count; i++)
            {
                var ship = theme.Manifest.Ships[i];
                var col = i % cols;
                var row = i / cols;
                var rect = new Rect(startX + col * (cardW + gap), startY + row * (cardH + gap), cardW, cardH);
                ctx.DrawRectangle(cardBg, cardBorder, rect, 10, 10);

                // Draw ship sprite large and crisp in upper half
                ShipSprites.Draw(ctx, theme, ship.Id, "desktop",
                    new Point(rect.X + rect.Width / 2, rect.Y + 128), 0, 1, 1.45, halo);

                var nameTxt = new FormattedText(ship.Label, System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 15, ink);
                ctx.DrawText(nameTxt, new Point(rect.X + 14, rect.Y + 151));

                var idTxt = new FormattedText($"{Path.GetFileName(ship.Sprite)} · scale {ship.Scale:0.##}x",
                    System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(FontFamily.Default), 11.5, accent);
                ctx.DrawText(idTxt, new Point(rect.X + 14, rect.Y + 172));

                var role = roleById.GetValueOrDefault(ship.Id, "Selectable class");
                var roleTxt = new FormattedText(role, System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 11.5, meta);
                ctx.DrawText(roleTxt, new Point(rect.X + 14, rect.Y + 190));
            }
        }
    }

    [AvaloniaFact]
    public void Terminal_stands_on_the_sea_side_of_its_port_and_its_pictures_ship_with_the_app()
    {
        foreach (var name in new[] { "terminal", "twin_towers" })
            Assert.True(Avalonia.Platform.AssetLoader.Exists(new Uri($"avares://Ferry.App/Assets/places/{name}.png")), name);
        var map = new FerryMapControl();
        var window = new Window { Content = map, Width = 1240, Height = 640 };
        window.Show();
        var view = map.View;
        foreach (var slot in MapLayout.Slots)
        {
            var x = slot.At.X * view.Scale + view.OffsetX;
            var box = map.TerminalBox(slot.At);
            Assert.True(slot.At.X < 400 ? box.X > x - 10 : box.Right < x + 10, slot.Place);
        }
        window.Close();
    }

    /// <summary>FERRY_FLEET_SCENE=folder writes the battle as numbered frames, to look at.</summary>
    [AvaloniaFact]
    public void Render_battle_frames_when_requested()
    {
        if (Environment.GetEnvironmentVariable("FERRY_FLEET_SCENE") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        MapPort At(string name, int slot, bool online, string ship, bool home = false) => new(home ? Guid.Empty : Guid.NewGuid(), name,
            MapLayout.Slots[slot].Place, MapLayout.Slots[slot].At, DeviceLook.Pc, online, home, MapLayout.Slots[slot].IsGold, ship);
        var map = new FerryMapControl
        {
            Scene = new MapScene([At("PC", 0, true, "battleship", true), At("Laptop", 2, false, "pirate_ship"), At("Rig", 1, true, "jong_nusantara")], [], []),
            ShowIdleFerry = true,
        };
        if (Environment.GetEnvironmentVariable("FERRY_FLEET_SHIPS")?.Split(',') is { Length: 3 } pick)
            map.Scene = map.Scene with { Ports = [At("PC", 0, true, pick[0], true), At("Laptop", 2, false, pick[1]), At("Rig", 1, true, pick[2])] };
        var window = new Window { Content = map, Width = 1240, Height = 640, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        for (var i = 0; i < 165; i++)
        {
            File.WriteAllBytes(Path.Combine(dir, $"{i:000}.png"), Shot(window));
            map.Step(TimeSpan.FromSeconds(1 / 15.0));
        }
        window.RequestedThemeVariant = ThemeVariant.Light;
        File.WriteAllBytes(Path.Combine(dir, "light.png"), Shot(window));
        map.Scene = map.Scene with { Ports = [At("Phone", 1, true, "jetski", true), At("PC", 0, true, "ferry"), At("Laptop", 2, false, "mini_sub")] };
        File.WriteAllBytes(Path.Combine(dir, "labuan.png"), Shot(window));
        window.RequestedThemeVariant = ThemeVariant.Dark;
        (window.Width, window.Height) = (390, 300);
        File.WriteAllBytes(Path.Combine(dir, "phone.png"), Shot(window));
        window.Close();
    }

    [AvaloniaFact]
    public void Render_fleet_preview_when_requested()
    {
        if (Environment.GetEnvironmentVariable("FERRY_FLEET_PREVIEW") is not { Length: > 0 } outPath) return;
        var theme = FleetThemeLoader.LoadEmbedded("borneo");
        var window = new Window { Content = new FleetShowcaseControl(theme), Width = 1064, Height = 1470, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllBytes(outPath, Shot(window));
        window.Close();
    }
}
