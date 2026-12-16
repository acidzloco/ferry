using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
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

    [Fact]
    public void Screenshot_demo_path_is_neutral()
    {
        Assert.DoesNotContain(Environment.UserName, DemoRoot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\ai\", DemoRoot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\'), DemoRoot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, DemoMachine.Name, StringComparison.OrdinalIgnoreCase);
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
        try
        {
            if (Directory.Exists(DemoRoot)) Directory.Delete(DemoRoot, true);
            Directory.CreateDirectory(DemoRoot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Cannot create the neutral demo folder {DemoRoot}: {e.Message}");
        }
        try
        {
            await RenderAsync(outDir);
        }
        finally
        {
            Directory.Delete(DemoRoot, true);
        }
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
        store.Save("PS5", new ConnectionProfile("192.168.1.40", 2121, Protocol.Ftp, ""), kind: SiteKind.PS5);
        store.Save("Phone", new ConnectionProfile("192.168.1.50", 2221, Protocol.Sftp, "ali"), kind: SiteKind.Phone);

        var ui = new RecordingDispatcher();
        var services = AppServices.Create(paths, new InMemorySecretStore(), ui,
            new ManualTicker(), new FakeDialogs(), Ferry.App.App.ApplyTheme,
            screenSource: () => new FakeScreenSource(), monitors: () => ["Monitor 1 — 3840×2160", "Monitor 2 — 2560×1440"],
            decoder: () => new FakeDecoder(), showViewer: _ => { }, machine: DemoMachine);
        var screen = services.Main.Screen!;
        screen.ConfigureOptions = o => { o.Port = 0; o.BindAddress = System.Net.IPAddress.Loopback; }; // never listens on the LAN
        screen.Mode = Ferry.Screen.Host.ScreenMode.AskEveryTime;
        for (var i = 0; i < 100 && !screen.IsListening; i++) { await Task.Delay(20); ui.RunAll(); }
        screen.NewCodeCommand.Execute(null); // show the big code (an in-memory demo, never saved)
        services.Main.Sites!.Reload();
        await services.Main.Server!.AddUserAsync("ali", "x", demo, false);
        await services.Main.Browse!.Local.NavigateAsync(demo);
        // One window per page, opened on that page: the sidebar's selection bar has no animation to catch mid-way.
        void Shoot(string key, string file)
        {
            services.Main.Go(key);
            var w = new MainWindow { DataContext = services.Main, Width = 1280, Height = 800 };
            w.Show();
            Settle();
            w.CaptureRenderedFrame()?.Save(Path.Combine(outDir, file), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            w.Close();
        }
        foreach (var page in services.Main.Pages) Shoot(page.Key, page.Key + ".png");

        var app = Avalonia.Application.Current!;
        var theme = app.RequestedThemeVariant;
        app.RequestedThemeVariant = ThemeVariant.Light;
        try { Shoot("overview", "overview-light.png"); }
        finally { app.RequestedThemeVariant = theme; }

        await screen.DisposeAsync();
    }
}
