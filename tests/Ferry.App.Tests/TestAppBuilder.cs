using Avalonia;
using Avalonia.Headless;
using Ferry.App.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Ferry.App.Tests;

public class TestAppBuilder
{
    // Real Skia rendering (off-screen) so screenshot tests can capture frames.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ferry.App.App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
