using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.Views;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

/// <summary>Renders the pages off-screen into docs/screenshots when FERRY_SCREENSHOTS points at that folder.</summary>
public class ScreenshotTests
{
    [AvaloniaFact]
    public async Task Render_pages()
    {
        var outDir = Environment.GetEnvironmentVariable("FERRY_SCREENSHOTS");
        if (string.IsNullOrEmpty(outDir)) return;
        Directory.CreateDirectory(outDir);
        using var dir = new TempDir();
        var demo = dir.Combine("Games");
        Directory.CreateDirectory(Path.Combine(demo, "PS5 backups"));
        File.WriteAllBytes(Path.Combine(demo, "game-update.pkg"), new byte[3_500_000]);
        File.WriteAllBytes(Path.Combine(demo, "save-data.zip"), new byte[420_000]);
        var ui = new RecordingDispatcher();
        var services = AppServices.Create(new AppPaths(dir.Combine("Ferry")), new InMemorySecretStore(), ui,
            new ManualTicker(), new FakeDialogs(), Ferry.App.App.ApplyTheme,
            screenSource: () => new FakeScreenSource(), monitors: () => ["Monitor 1 — 3840×2160", "Monitor 2 — 2560×1440"]);
        var screen = services.Main.Screen!;
        screen.ConfigureOptions = o => { o.Port = 0; o.BindAddress = System.Net.IPAddress.Loopback; }; // never listens on the LAN
        screen.Mode = Ferry.Screen.Host.ScreenMode.AskEveryTime;
        for (var i = 0; i < 100 && !screen.IsListening; i++) { await Task.Delay(20); ui.RunAll(); }
        screen.NewCodeCommand.Execute(null); // show the big code (an in-memory demo, never saved)
        services.Main.Sites!.Reload();
        await services.Main.Server!.AddUserAsync("ali", "x", demo, false);
        var w = new MainWindow { DataContext = services.Main, Width = 1280, Height = 800 };
        w.Show();
        await services.Main.Browse!.Local.NavigateAsync(demo);
        foreach (var page in services.Main.Pages)
        {
            services.Main.SelectedPage = page;
            Dispatcher.UIThread.RunJobs();
            w.CaptureRenderedFrame()?.Save(Path.Combine(outDir, page.Key + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        w.Close();
        await screen.DisposeAsync();
    }
}
