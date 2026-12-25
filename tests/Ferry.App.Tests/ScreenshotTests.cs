using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Ferry.App.ViewModels;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.Views;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

/// <summary>Renders the pages off-screen into docs/screenshots when FERRY_SCREENSHOTS points at that folder.</summary>
public class ScreenshotTests
{
    /// <summary>
    /// Where the demo files live while the screenshots are taken: <c>&lt;system drive&gt;\FerryDemo</c>, so no user
    /// name or project folder shows in a breadcrumb or a user's folder. Created only while rendering, deleted after.
    /// </summary>
    internal static string DemoRoot => Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "FerryDemo");

    /// <summary>A made-up machine for the Overview (never this PC's real name or address).</summary>
    internal static readonly MachineInfo DemoMachine = new("FERRY-PC", "Windows 11", "NVIDIA GeForce RTX 4090", null, "192.168.1.20");

    /// <summary>A made-up AI program for the shots (no user name in its path).</summary>
    internal static readonly Ferry.Core.Ai.AiClientIdentity DemoAiClient =
        new(new string('c', 64), "claude.exe", @"C:\Program Files\Claude\claude.exe", null, null, false);

    private sealed class NoPipe : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoProcesses : Ferry.Core.Ai.IProcessInfo
    {
        public string? ImagePath(int pid) => null;
        public int? ParentId(int pid) => null;
        public DateTime? StartTimeUtc(int pid) => null;
        public string? CommandLine(int pid) => null;
    }

    [Fact]
    public void Screenshot_demo_path_is_neutral()
    {
        Assert.DoesNotContain(Environment.UserName, DemoRoot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\ai\", DemoRoot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\'), DemoRoot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, DemoMachine.Name, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_demo_folder_that_Ferry_did_not_make_is_never_touched()
    {
        using var dir = new TempDir();
        var mine = Directory.CreateDirectory(dir.Combine("FerryDemo")).FullName;
        File.WriteAllText(Path.Combine(mine, "my-notes.txt"), "keep me");

        Assert.False(TryPrepareDemo(mine));
        RemoveDemo(mine);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(mine, "my-notes.txt")));

        var ours = dir.Combine("Fresh");
        Assert.True(TryPrepareDemo(ours));
        File.WriteAllText(Path.Combine(ours, "x.bin"), "x");
        Assert.True(TryPrepareDemo(ours)); // a leftover from an earlier render is ours: cleaned and reused
        Assert.False(File.Exists(Path.Combine(ours, "x.bin")));
        RemoveDemo(ours);
        Assert.False(Directory.Exists(ours));
    }

    private static void Settle()
    {
        // Let the sidebar's selection indicator finish its animation before capturing.
        for (var i = 0; i < 40; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Render_pages()
    {
        var outDir = Environment.GetEnvironmentVariable("FERRY_SCREENSHOTS");
        if (string.IsNullOrEmpty(outDir)) return;
        Directory.CreateDirectory(outDir);
        bool ready;
        try
        {
            ready = TryPrepareDemo(DemoRoot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Cannot create the neutral demo folder {DemoRoot}: {e.Message}");
            return;
        }
        if (!ready) Assert.Skip($"{DemoRoot} already exists and is not Ferry's demo folder; left alone.");
        try
        {
            await RenderAsync(outDir);
        }
        finally
        {
            RemoveDemo(DemoRoot);
        }
    }

    private const string DemoMarker = ".ferry-screenshot-demo";

    /// <summary>
    /// Makes an empty demo folder at <paramref name="root"/>. A folder that is already there is reused only if it carries
    /// Ferry's marker (a leftover from an earlier render); anyone else's folder is never emptied: returns false.
    /// </summary>
    internal static bool TryPrepareDemo(string root)
    {
        if (Directory.Exists(root))
        {
            if (!File.Exists(Path.Combine(root, DemoMarker))) return false;
            Directory.Delete(root, true);
        }
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, DemoMarker), "Made by Ferry's screenshot test; deleted after rendering.");
        return true;
    }

    /// <summary>Deletes the demo folder, but only if it is Ferry's (has the marker).</summary>
    internal static void RemoveDemo(string root)
    {
        if (File.Exists(Path.Combine(root, DemoMarker))) Directory.Delete(root, true);
    }

    private static async Task RenderAsync(string outDir)
    {
        using var appData = new TempDir(); // app settings only; never shown on a page
        var demo = Path.Combine(DemoRoot, "Games");
        Directory.CreateDirectory(Path.Combine(demo, "PS5 backups"));
        File.WriteAllBytes(Path.Combine(demo, "game-update.pkg"), new byte[3_500_000]);
        File.WriteAllBytes(Path.Combine(demo, "save-data.zip"), new byte[420_000]);
        var paths = new AppPaths(appData.Combine("Ferry"));
        Directory.CreateDirectory(paths.Root);
        var store = new SiteStore(paths.Sites, new InMemorySecretStore());
        store.Save("Rig 4090", new ConnectionProfile("192.168.1.30", 2121, Protocol.Ftp, "ali"), kind: SiteKind.PC);
        var ps5 = store.Save("PS5", new ConnectionProfile("192.168.1.40", 2121, Protocol.Ftp, "", MaxConnections: 1), kind: SiteKind.PS5);
        // Push on with two staged files; the console "answers" offline without any network (see pushPreflight below).
        var staging = Path.Combine(DemoRoot, "FerryStaging", "PS5");
        Directory.CreateDirectory(staging);
        File.WriteAllBytes(Path.Combine(staging, "game-update.pkg"), new byte[2_000_000]);
        File.WriteAllBytes(Path.Combine(staging, "clip.mp4"), new byte[800_000]);
        store.UpdatePush(ps5.Id, staging, Site.DefaultPushTarget, enabled: true, verifyReadBack: false);
        store.Save("Phone", new ConnectionProfile("192.168.1.50", 2221, Protocol.Sftp, "ali"), kind: SiteKind.Phone);

        // AI helpers: one read-only folder and one remembered program (a neutral path), switched on after the page shots.
        new SettingsStore(paths.Settings).Save(new AppSettings
        {
            Ai = new AiSettings { Folders = [new Ferry.Core.Ai.AiFolder("Games", demo, ReadOnly: true)] },
        });
        new Ferry.Core.Ai.AiClientStore(Path.Combine(paths.Root, "ai-clients.json"), TimeProvider.System)
            .Remember(DemoAiClient);

        using (var book = new Ferry.Core.Logs.Logbook(paths.Logbook))
        {
            var day = new DateTimeOffset(2026, 12, 24, 19, 30, 0, TimeSpan.Zero);
            void Line(int minute, Ferry.Core.Logs.LogbookKind kind, string device, string text) => book.Add(new(day.AddMinutes(minute), kind, device, text));
            Line(0, Ferry.Core.Logs.LogbookKind.SignIn, "Phone", "signed in to the server from 192.168.1.50 · TLS");
            Line(2, Ferry.Core.Logs.LogbookKind.File, "Phone", "upload holiday-2026.mp4 · 953.7 MB · done");
            Line(9, Ferry.Core.Logs.LogbookKind.Refused, "192.168.1.77", "server sign-in refused · login incorrect");
            Line(14, Ferry.Core.Logs.LogbookKind.Screen, "Phone", "started viewing your screen from 192.168.1.50");
            Line(15, Ferry.Core.Logs.LogbookKind.Control, "Phone", "control given · from 192.168.1.50");
            Line(31, Ferry.Core.Logs.LogbookKind.Control, "Phone", "control stopped · stopped by host");
            Line(40, Ferry.Core.Logs.LogbookKind.Screen, "Phone", "stopped viewing · session ended");
            Line(52, Ferry.Core.Logs.LogbookKind.File, "Rig 4090", "download save-backup.zip · 762.9 MB · done");
        }

        var ui = new RecordingDispatcher();
        var ticker = new ManualTicker();
        var services = AppServices.Create(paths, new InMemorySecretStore(), ui,
            ticker, new FakeDialogs(), Ferry.App.App.ApplyTheme,
            screenSource: () => new FakeScreenSource(), monitors: () => ["Monitor 1 — 3840×2160", "Monitor 2 — 2560×1440"],
            decoder: () => new FakeDecoder(), showViewer: _ => { }, machine: DemoMachine,
            pushPreflight: (_, _, _) => Task.FromResult(Ferry.Core.Push.PreflightResult.Offline), // never touches the network
            createMcpPipe: _ => new NoPipe(), processes: new NoProcesses(), // no real pipe is ever created
            presenceProbe: (_, _, _) => Task.FromResult(true),
            discoveryTransport: () => new Ferry.Core.Tests.TestUtil.SilentMdns(), // never this network's real devices
            mcpShimPath: @"C:\Program Files\Ferry\ferry-mcp.exe"); // never this PC's real build folder
        var screen = services.Main.Screen!;
        screen.ConfigureOptions = o => { o.Port = 0; o.BindAddress = System.Net.IPAddress.Loopback; }; // never listens on the LAN
        screen.Mode = Ferry.Screen.Host.ScreenMode.AskEveryTime;
        for (var i = 0; i < 100 && !screen.IsListening; i++) { await Task.Delay(20); ui.RunAll(); }
        screen.NewCodeCommand.Execute(null); // show the big code (an in-memory demo, never saved)
        services.Main.Sites!.Reload();
        await services.Main.Server!.AddUserAsync("ali", "x", demo, false);
        // The folder size is counted in the background: wait for it, so the Users row shows it.
        for (var i = 0; i < 250 && services.Main.Server.Users.Any(u => u.Used == ""); i++) { await Task.Delay(20); ui.RunAll(); }
        await services.Main.Browse!.Local.NavigateAsync(demo);
        // Staged files count as ready after 5 s unchanged; wait for the card's "PS5 offline — 2 waiting".
        var card = services.Main.Overview!.Devices.Single(d => d.IsPs5);
        for (var i = 0; i < 600 && card.PushLine != "PS5 offline — 2 waiting"; i++) { await Task.Delay(50); ui.RunAll(); }
        Assert.Equal("PS5 offline — 2 waiting", card.PushLine);
        await services.Main.Browse.Queue.TickAsync(); // the transfer list shows Push's two files
        await services.Main.Overview.DevicePresence.CheckNowAsync(); // the made-up devices "answer"
        ui.RunAll();
        // One window per page, opened on that page: the sidebar's selection bar has no animation to catch mid-way.
        void Shoot(string key, string file, int height = 800, int width = 1280, double scaling = 1)
        {
            services.Main.Go(key);
            var w = new MainWindow { DataContext = services.Main, Width = width, Height = height };
            w.SetRenderScaling(scaling);
            w.Show();
            Settle();
            w.CaptureRenderedFrame()?.Save(Path.Combine(outDir, file), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            w.Close();
        }
        // Made-up files under way on the map (the Queue page has its own demo rows).
        var ids = services.Main.Sites.Sites.ToDictionary(r => r.Name, r => r.Site.Id);
        IReadOnlyList<LiveTransfer> moving =
        [
            new(ids["Phone"], Guid.NewGuid(), "holiday-2026.mp4", true, Ferry.Core.Transfer.TransferState.Running, 1_000_000_000, 640_000_000, 48_000_000),
            new(ids["Rig 4090"], Guid.NewGuid(), "save-backup.zip", false, Ferry.Core.Transfer.TransferState.Running, 800_000_000, 610_000_000, 96_000_000),
        ];
        typeof(MapViewModel).GetField("_live", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(services.Main.Overview.Map, () => moving);
        ticker.Fire();
        ui.RunAll();
        foreach (var page in services.Main.Pages) Shoot(page.Key, page.Key + ".png");

        var app = Avalonia.Application.Current!;
        var theme = app.RequestedThemeVariant;
        app.RequestedThemeVariant = ThemeVariant.Light;
        try { Shoot("overview", "overview-light.png"); Shoot("overview", "overview-narrow.png", 560, 900); }
        finally { app.RequestedThemeVariant = theme; }

        // Last-seen screens: made-up pictures, never a real screen.
        var seen = services.Main.Sites!.Sites.Where(s => s.Site.Kind != Ferry.Core.Sites.SiteKind.PS5).Select(s => s.Site).ToList();
        for (var i = 0; i < seen.Count; i++)
        {
            var phone = seen[i].Kind == Ferry.Core.Sites.SiteKind.Phone;
            services.LastScreens!.Put(seen[i].Id, DemoScreen(phone ? 540 : 960, phone ? 960 : 540, i));
        }
        ui.RunAll();
        Shoot("overview", "overview-150.png", 800, 1272, 1.5); // scaled displays
        Shoot("overview", "overview-150-max.png", 1392, 2560, 1.5);
        Shoot("overview", "overview-ultrawide.png", 1400, 3440);
        Shoot("overview", "overview-pictures.png");
        foreach (var s in seen) services.LastScreens!.Remove(s.Id);
        ui.RunAll();

        // Edit map, and an own picture (a drawn one).
        var mapEdit = services.Main.Overview!.Edit!;
        mapEdit.EditCommand.Execute(null);
        Shoot("overview", "overview-edit.png");
        var drawn = DemoScreen(960, 562, 1);
        using (var bmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(drawn.Width, drawn.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque)))
        {
            System.Runtime.InteropServices.Marshal.Copy(drawn.Bgra, 0, bmp.GetPixels(), drawn.Bgra.Length);
            using var png = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            Assert.Null(await mapEdit.Store.SetPictureAsync(png.AsStream()));
        }
        Shoot("overview", "overview-own-edit-narrow.png", 900, 560);
        await mapEdit.DoneCommand.ExecuteAsync(null);
        Shoot("overview", "overview-own.png");
        mapEdit.EditCommand.Execute(null);
        mapEdit.UseMalaysiaCommand.Execute(null);
        await mapEdit.DoneCommand.ExecuteAsync(null);

        // AI helpers on: the Settings section, the Overview card and one write approval popup.
        await services.Main.Ai!.SetEnabledAsync(true);
        ui.RunAll();
        Shoot("settings", "settings-ai.png", 1150);
        Shoot("overview", "overview-ai-on.png");
        services.Main.Go("overview");
        var shown = new MainWindow { DataContext = services.Main, Width = 1280, Height = 800 };
        shown.Show();
        var dialogs = new DialogService(() => shown);
        var ask = dialogs.ApproveAiWriteAsync(new Ferry.Core.Ai.AiWriteRequest(DemoAiClient, "download", "site:PS5/data/ferry/saves",
            "local:Games/PS5 backups", 2_400_000, 3, 0, 1, null), CancellationToken.None);
        for (var i = 0; i < 60; i++) { Settle(); Thread.Sleep(10); } // the dialog fades in on real time
        shown.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "ai-approval.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        shown.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None);
        shown.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None);
        for (var i = 0; i < 60 && !ask.IsCompleted; i++) { Settle(); Thread.Sleep(10); }
        shown.Close();
        await services.Main.Ai.DisposeAsync();

        await screen.DisposeAsync();
        await services.Main.Push!.DisposeAsync();
    }

    /// <summary>A drawn desktop: a bar, two windows and some lines.</summary>
    private static Ferry.Screen.Viewer.DecodedFrame DemoScreen(int w, int h, int n)
    {
        var px = new byte[w * h * 4];
        void Fill(int x0, int y0, int x1, int y1, int rgb)
        {
            for (var y = Math.Max(0, y0); y < Math.Min(h, y1); y++)
                for (var x = Math.Max(0, x0); x < Math.Min(w, x1); x++)
                    (px[(y * w + x) * 4], px[(y * w + x) * 4 + 1], px[(y * w + x) * 4 + 2], px[(y * w + x) * 4 + 3]) = ((byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16), 255);
        }
        int[] wall = [0x24506B, 0x5B3F78, 0x2F6B4F, 0x7A4B2C];
        Fill(0, 0, w, h, wall[n % wall.Length]);
        Fill(0, h - h / 18, w, h, 0x11161C);
        Fill(w / 14, h / 10, w * 3 / 5, h * 4 / 5, 0xEEF2F5);
        Fill(w / 14, h / 10, w * 3 / 5, h / 10 + h / 20, 0x3A4754);
        for (var i = 0; i < 9; i++) Fill(w / 10, h / 5 + i * h / 16, w / 10 + w * (2 + (i * 5 + n) % 4) / 12, h / 5 + i * h / 16 + h / 60, 0x9AA7B2);
        Fill(w * 13 / 20, h / 4, w * 19 / 20, h * 7 / 10, 0x1B232B);
        for (var i = 0; i < 12; i++) Fill(w * 2 / 3 + i * w / 48, h * 6 / 10 - h * ((i * 7 + n * 3) % 9) / 40, w * 2 / 3 + i * w / 48 + w / 80, h * 13 / 20, 0x35D0A5);
        return new Ferry.Screen.Viewer.DecodedFrame(0, w, h, px);
    }
}
