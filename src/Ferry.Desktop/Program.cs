using Avalonia;

namespace Ferry.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Ferry.App.App.CreateSecretStore = paths => new DpapiSecretStore(paths.Secrets);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ferry.App.App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
