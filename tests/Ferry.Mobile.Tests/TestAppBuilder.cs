using Avalonia;
using Avalonia.Headless;
using Ferry.Mobile.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Ferry.Mobile.Tests;

public class TestAppBuilder
{
    // Real Skia rendering (off-screen) so screenshot tests can capture frames; never a desktop or phone capture.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ferry.Mobile.MobileApp>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
