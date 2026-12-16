using Avalonia;
using Ferry.App.ViewModels;

namespace Ferry.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Ferry.App.App.CreateMainViewModel = () => new MainViewModel();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ferry.App.App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
