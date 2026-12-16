using Avalonia;
using Ferry.App.Services;

namespace Ferry.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var trayLaunch = LifecycleController.IsTrayLaunch(args);
        using var instance = SingleInstance.TryAcquire();
        if (instance == null)
        {
            // Already running for this user: bring it forward (a sign-in --tray start stays quiet).
            if (!trayLaunch) SingleInstance.SignalExisting();
            return;
        }
        instance.Activated += () => Ferry.App.App.RequestShow();
        instance.OnError = e => Ferry.App.App.ReportError("single-instance listener", e);
        Ferry.App.App.LaunchArgs = args;
        Ferry.App.App.CreateSecretStore = paths => new DpapiSecretStore(paths.Secrets);
        Ferry.App.App.CreateStartup = () => new RunKeyStartup(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Ferry.exe"));
        Ferry.App.App.CreateNetworkTrust = () => new Ferry.Core.Server.NetworkTrust(
            new Ferry.Core.Server.SystemAdapterLookup(WindowsNetworkProfiles.Provider()));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ferry.App.App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
