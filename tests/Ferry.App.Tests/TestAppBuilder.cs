using Avalonia;
using Avalonia.Headless;
using Ferry.App.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Ferry.App.Tests;

public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ferry.App.App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
