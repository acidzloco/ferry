using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Ferry.App.Services;
using Ferry.App.Views;
using Ferry.Core.Sites;

namespace Ferry.App;

public partial class App : Application
{
    private static volatile Action? _showWindow;
    private static volatile bool _showPending;
    private static volatile ILog? _log;

    /// <summary>Errors from platform helpers (e.g. the single-instance listener) go to Ferry's log once it exists.</summary>
    public static void ReportError(string what, Exception error) => _log?.Error(what, error);

    /// <summary>Set by the platform head: the secret store for this platform (Windows: DPAPI).</summary>
    public static Func<AppPaths, ISecretStore>? CreateSecretStore { get; set; }

    /// <summary>Set by the platform head: start-at-sign-in registration (Windows: HKCU Run key).</summary>
    public static Func<IStartupRegistration>? CreateStartup { get; set; }

    /// <summary>The platform's network trust (Windows: real Public/Private profiles). Null = Core default.</summary>
    public static Func<Ferry.Core.Server.NetworkTrust>? CreateNetworkTrust { get; set; }

    /// <summary>The system firewall, for the network check in Add device. Null = it cannot be read here.</summary>
    public static Func<Services.IFirewall>? CreateFirewall { get; set; }

    /// <summary>Set by the platform head: captures and encodes this device's screen (Windows: DXGI + Media Foundation).
    /// Null = remote screen hosting is not available on this platform.</summary>
    public static Func<Ferry.Screen.Host.IScreenSource>? CreateScreenSource { get; set; }

    /// <summary>Set by the platform head: an H.264 decoder for viewing a remote screen (null = viewing unavailable).</summary>
    public static Func<Ferry.Screen.Viewer.IScreenDecoder>? CreateDecoder { get; set; }

    /// <summary>Set by the platform head: what this PC plays, for a viewer (loopback of the output device, never a
    /// microphone). Null = the host can't share sound here.</summary>
    public static Func<Ferry.Screen.Host.IAudioSource>? CreateAudioSource { get; set; }

    /// <summary>Set by the platform head: plays a remote screen's sound (null = the viewer is silent).</summary>
    public static Func<Ferry.Screen.Viewer.IAudioOutput>? CreateAudioOutput { get; set; }

    /// <summary>Set by the platform head: the monitors a user can pick to share ("Monitor 1 — 1920×1080", …).</summary>
    public static Func<IReadOnlyList<string>>? ListMonitors { get; set; }

    /// <summary>The monitors for the viewer-side picker (Windows); null where screen sharing isn't available.</summary>
    public static Func<IReadOnlyList<Ferry.Screen.Protocol.MonitorEntry>>? ListMonitorEntries { get; set; }

    /// <summary>User-facing desktop app windows for per-window capture (Windows); null on other platforms.</summary>
    public static Func<IReadOnlyList<Ferry.Screen.Protocol.CaptureSource>>? ListWindowSources { get; set; }

    /// <summary>Input injection for "Allow control for this session" (Windows SendInput); null = no control offered.</summary>
    public static Func<Ferry.Screen.Host.IInputInjector>? CreateInputInjector { get; set; }

    /// <summary>The stop hotkey + host-mouse watch while a viewer has control (Windows).</summary>
    public static Func<Ferry.Screen.Host.IHostInputGuard>? CreateInputGuard { get; set; }

    /// <summary>The graphics card's name for the Overview (set by the platform head).</summary>
    public static Func<string?>? GpuName { get; set; }

    /// <summary>Finds and starts Moonlight / chiaki-ng / PS Remote Play for "Play" (set by the platform head).</summary>
    public static Func<Services.IAppLauncher>? CreateLauncher { get; set; }

    /// <summary>Opens the AI helpers pipe for a serve loop (stream, client pid, ct) and returns what closes it (set by the
    /// platform head; null = no AI helpers on this platform).</summary>
    public static Func<Func<Stream, int, CancellationToken, Task>, IAsyncDisposable>? CreateMcpPipe { get; set; }

    /// <summary>Who is at the other end of a pipe (Windows: process image path, parent, start time, command line).
    /// Null = AI helpers are not available on this platform.</summary>
    public static Func<Ferry.Core.Ai.IProcessInfo>? CreateProcessInfo { get; set; }

    /// <summary>Command-line arguments (e.g. --tray when started at sign-in).</summary>
    public static string[] LaunchArgs { get; set; } = [];

    /// <summary>Another launch asked this copy to show itself. Safe from any thread.</summary>
    /// <remarks>
    /// Before the app is set up this only remembers the request: touching the dispatcher from a pool thread that
    /// early would make that thread the UI thread and crash start-up.
    /// </remarks>
    public static bool RequestShow()
    {
        if (_showWindow is not { } show)
        {
            _showPending = true;
            return false;
        }
        Dispatcher.UIThread.Post(show);
        return true;
    }

    internal static bool ShowPending => _showPending;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public static void ApplyTheme(string theme)
    {
        if (Current != null) Current.RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && CreateSecretStore != null)
            Run(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    private void Run(IClassicDesktopStyleApplicationLifetime desktop)
    {
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown; // hiding the window must not end the app
        var icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Ferry.App/Assets/ferry.ico")));
        var window = new MainWindow { Icon = icon };
        var paths = AppPaths.Default;
        Directory.CreateDirectory(paths.Root);

        void ShowWindow()
        {
            if (!window.IsVisible) window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        // A dialog (e.g. a file conflict) while hidden in the tray brings the window back first.
        var dialogs = new DialogService(() =>
        {
            if (!window.IsVisible) ShowWindow();
            return TopLevel.GetTopLevel(window);
        });
        var services = AppServices.Create(paths, CreateSecretStore!(paths), new AvaloniaUiDispatcher(), new AvaloniaTicker(),
            dialogs, ApplyTheme, startup: CreateStartup?.Invoke(), trust: CreateNetworkTrust?.Invoke(),
            screenSource: CreateScreenSource, monitors: ListMonitors, decoder: CreateDecoder,
            audioSource: CreateAudioSource, audioOutput: CreateAudioOutput,
            monitorEntries: ListMonitorEntries, windowSources: ListWindowSources, inputInjector: CreateInputInjector, inputGuard: CreateInputGuard?.Invoke(),
            firewall: CreateFirewall?.Invoke(), showAddDevice: create => Views.AddDeviceWindow.Open(window, create),
            createMcpPipe: CreateMcpPipe, processes: CreateProcessInfo?.Invoke(),
            launcher: CreateLauncher?.Invoke(), machine: Services.MachineInfo.Detect(GpuName), showViewer: vm =>
            {
                new Views.ScreenViewerWindow { DataContext = vm }.Show();
                _ = vm.StartAsync(); // reports its own errors in the window
            });
        var log = services.Log;
        _log = log;
        InstallSafetyNet(log, dialogs);
        window.DataContext = services.Main;
        // Wi-Fi / Tailscale coming up after a tray start, or another network: keep This PC's address current.
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) => _ = Task.Run(() =>
        {
            try
            {
                var (tailscale, lan) = Services.MachineInfo.CurrentAddresses();
                Dispatcher.UIThread.Post(() => services.Main.Overview?.ThisPc.SetAddresses(tailscale, lan));
            }
            catch (System.Net.NetworkInformation.NetworkInformationException) { /* keep the last known address */ }
        });
        var server = services.Main.Server!;
        var screen = services.Main.Screen!;
        var queue = services.Main.Browse!.Queue;
        var lifecycle = new LifecycleController(() => services.Settings, _ => services.SaveSettings(),
            () => server.IsRunning || queue.HasWork || screen.IsListening, () => dialogs.IsOpen);

        var exiting = false;
        TrayIcon tray = null!;
        tray = CreateTray(icon, server, screen, services.Main.Ai, ShowWindow, () => _ = ConfirmThenExitAsync());

        // Exiting drops queued/running transfers: ask first (the window comes back to show the question).
        async Task ConfirmThenExitAsync()
        {
            if (exiting) return;
            var active = queue.ActiveCount;
            if (LifecycleController.ExitWarning(active) is { } warning)
            {
                if (!await dialogs.ConfirmAsync("Exit Ferry?", warning))
                {
                    log.Info($"Exit cancelled: {active} transfer(s) active");
                    return;
                }
                log.Info($"Exit confirmed with {active} transfer(s) active");
            }
            await ExitAsync();
        }

        async Task ExitAsync()
        {
            if (exiting) return;
            exiting = true;
            await services.ShutdownAsync();
            tray.IsVisible = false;
            Dispatcher.UIThread.Post(() => desktop.Shutdown()); // posted: never re-enter Close from inside Closing
        }

        void EndSession()
        {
            if (exiting) return;
            exiting = true;
            services.ShutdownForSessionEnd();
            tray.IsVisible = false;
        }

        // Windows is signing out or shutting down: save fast and never block it.
        desktop.ShutdownRequested += (_, _) => EndSession();

        window.Closing += async (_, e) =>
        {
            if (exiting) return; // our own final close
            var kind = e.CloseReason switch
            {
                WindowCloseReason.OSShutdown => CloseKind.SessionEnd,
                WindowCloseReason.ApplicationShutdown => CloseKind.AppExit,
                _ => CloseKind.UserClose,
            };
            if (kind == CloseKind.SessionEnd)
            {
                EndSession();
                return;
            }
            e.Cancel = true;
            switch (lifecycle.OnClose(kind, out var notice))
            {
                case CloseAction.Stay:
                    return; // answer the question on screen first
                case CloseAction.Hide:
                    if (notice != null) await dialogs.ShowErrorAsync("Ferry keeps running", notice);
                    window.Hide();
                    log.Info("Window hidden to the tray");
                    break;
                default:
                    if (kind == CloseKind.UserClose) await ConfirmThenExitAsync();
                    else await ExitAsync();
                    break;
            }
        };

        if (LifecycleController.IsTrayLaunch(LaunchArgs))
        {
            Dispatcher.UIThread.Post(async () =>
            {
                if (await services.StartAsync(trayLaunch: true)) ShowWindow(); // the server could not start: show why
            });
        }
        else
        {
            WindowHooks.OnFirstOpen(window, () => services.StartAsync()); // Opened fires again after every restore from the tray
            desktop.MainWindow = window;
        }
        _showWindow = ShowWindow;
        if (_showPending) Dispatcher.UIThread.Post(ShowWindow); // someone opened Ferry again while it was starting
    }

    /// <summary>"Stop screen sharing": in the tray menu only while someone is viewing the screen.</summary>
    internal static NativeMenuItem CreateStopSharingItem(ViewModels.RemoteScreenViewModel screen)
    {
        var item = new NativeMenuItem("Stop screen sharing") { IsVisible = screen.IsSharing };
        item.Click += (_, _) => screen.StopSharingCommand.Execute(null);
        screen.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(screen.IsSharing)) item.IsVisible = screen.IsSharing;
        };
        return item;
    }

    /// <summary>"Stop AI helpers" (the kill switch): in the tray menu only while AI helpers are on.</summary>
    internal static NativeMenuItem CreateStopAiItem(Services.AiHelpersService ai)
    {
        var item = new NativeMenuItem("Stop AI helpers") { IsVisible = ai.Enabled };
        item.Click += async (_, _) => await ai.StopAllAsync();
        ai.Changed += () => item.IsVisible = ai.Enabled;
        return item;
    }

    /// <summary>Banner + tray tooltip while someone watches (see <see cref="Views.SharingIndicator"/>).</summary>
    internal static Views.SharingIndicator CreateSharingIndicator(ViewModels.RemoteScreenViewModel screen, Action<string?> setTooltip) =>
        new(screen, setTooltip);

    private Views.SharingIndicator? _sharing;

    private TrayIcon CreateTray(WindowIcon icon, ViewModels.ServerViewModel server, ViewModels.RemoteScreenViewModel screen,
        Services.AiHelpersService? ai, Action show, Action exit)
    {
        var open = new NativeMenuItem("Open Ferry");
        open.Click += (_, _) => show();
        var toggle = new NativeMenuItem();
        toggle.Click += async (_, _) =>
        {
            if (server.IsRunning) await server.StopCommand.ExecuteAsync(null);
            else
            {
                await server.StartCommand.ExecuteAsync(null);
                if (!server.IsRunning) show(); // e.g. "Add a user first"
            }
        };
        var quit = new NativeMenuItem("Exit");
        quit.Click += (_, _) => exit();
        var tray = new TrayIcon
        {
            Icon = icon,
            Menu = new NativeMenu { Items = { open, toggle, CreateStopSharingItem(screen), new NativeMenuItemSeparator(), quit } },
        };
        if (ai != null) tray.Menu.Items.Insert(3, CreateStopAiItem(ai));
        tray.Clicked += (_, _) => show();
        string? sharingTip = null;
        _sharing = CreateSharingIndicator(screen, tip => { sharingTip = tip; Refresh(); });

        void Refresh()
        {
            tray.ToolTipText = sharingTip ?? LifecycleController.TrayTooltip(server.IsRunning, server.ActualPort);
            toggle.Header = server.IsRunning ? "Turn server off" : "Turn server on";
        }
        server.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(server.IsRunning) or nameof(server.ActualPort)) Refresh();
        };
        Refresh();
        TrayIcon.SetIcons(this, [tray]);
        return tray;
    }

    /// <summary>Unexpected errors are logged and shown instead of closing Ferry.</summary>
    private static void InstallSafetyNet(ILog log, IDialogService dialogs)
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            log.Error("Unexpected error", e.Exception);
            e.Handled = true;
            _ = dialogs.ShowErrorAsync("Something went wrong",
                $"{e.Exception.Message}\n\nFerry kept running. Details are in {Path.Combine(AppPaths.Default.Logs, "ferry.log")}.");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.Error("Background task error", e.Exception);
            e.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error("Fatal error", e.ExceptionObject as Exception);
    }
}
