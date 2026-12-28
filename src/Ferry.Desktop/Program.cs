using Avalonia;
using Ferry.App.Services;

namespace Ferry.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var program = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Ferry.exe");
        // The admin copy behind "Allow" (WindowsFirewall.AllowAsync): that one job, no window, nothing else of Ferry runs.
        if (args is [WindowsFirewall.AllowSwitch]) return WindowsFirewall.AllowNow(program);
        var trayLaunch = LifecycleController.IsTrayLaunch(args);
        using var instance = SingleInstance.TryAcquire();
        if (instance == null)
        {
            // Already running for this user: bring it forward (a sign-in --tray start stays quiet).
            if (!trayLaunch) SingleInstance.SignalExisting();
            return 0;
        }
        instance.Activated += () => Ferry.App.App.RequestShow();
        instance.OnError = e => Ferry.App.App.ReportError("single-instance listener", e);
        Ferry.App.App.LaunchArgs = args;
        Ferry.App.App.CreateSecretStore = paths => new DpapiSecretStore(paths.Secrets);
        Ferry.App.App.CreateStartup = () => new RunKeyStartup(program);
        Ferry.App.App.CreateNetworkTrust = () => new Ferry.Core.Server.NetworkTrust(
            new Ferry.Core.Server.SystemAdapterLookup(WindowsNetworkProfiles.Snapshot));
        Ferry.App.App.CreateFirewall = () => new WindowsFirewall(program);
        // Remote screen: DXGI Desktop Duplication + Media Foundation H.264. Nothing is captured until the host allows a viewer.
        Ferry.App.App.CreateScreenSource = () => new Ferry.Screen.Windows.Codec.WindowsScreenSource(fps: 60);
        Ferry.App.App.CreateDecoder = () => new Ferry.Screen.Windows.Codec.MfH264Decoder();
        // Remote screen sound: WASAPI loopback of the default output device (never a microphone); nothing is captured
        // unless the host turned "Share sound" on and allowed a viewer that asked for sound.
        Ferry.App.App.CreateAudioSource = () => new Ferry.Screen.Windows.Sound.WasapiLoopbackSource();
        Ferry.App.App.CreateAudioOutput = () => new Ferry.Screen.Windows.Sound.WasapiAudioOutput();
        Ferry.App.App.ListMonitors = () => Ferry.Screen.Windows.Capture.DxgiDuplicationSet.ListMonitors()
            .Select(m => $"Monitor {m.Index + 1} — {m.Rect.Width}×{m.Rect.Height}").ToList();
        Ferry.App.App.ListMonitorEntries = Ferry.Screen.Windows.Input.WindowsMonitors.Entries;
        Ferry.App.App.ListWindowSources = Ferry.Screen.Windows.Capture.WindowEnumerator.ListWindows;
        Ferry.App.App.CreateInputInjector = () => new Ferry.Screen.Windows.Input.SendInputInjector();
        Ferry.App.App.CreateInputGuard = () => new Ferry.Screen.Windows.Input.HostInputGuard();
        Ferry.App.App.GpuName = () => Ferry.Screen.Windows.Capture.DxgiDuplicationSet.ListMonitors().FirstOrDefault()?.Adapter;
        Ferry.App.App.CreateLauncher = () => new Ferry.App.Services.AppLauncher();
        Ferry.App.App.CreateProcessInfo = () => new WindowsProcessInfo();
        Ferry.App.App.CreateMcpPipe = serve =>
        {
            var host = new McpPipeHost(serve, Ferry.Core.Ai.McpPipeName.Current());
            host.Start();
            return host;
        };
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ferry.App.App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
