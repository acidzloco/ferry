using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Services;

/// <summary>The phone app's composition: stores, log and view models built over what the head supplies.</summary>
public sealed class MobileComposition
{
    private readonly Func<string, int, string?, IScreenConnection> _connect;

    /// <param name="connect">Opens a remote-screen connection (host, port, pin); tests pass a fake. Default: a real
    /// <see cref="ScreenClient"/> signed with the phone's Keystore key, asking for sound.</param>
    public MobileComposition(IPlatform platform, IUiDispatcher? ui = null, TimeProvider? time = null,
        Func<string, int, string?, IScreenConnection>? connect = null, ITicker? ticker = null)
    {
        Platform = platform;
        Directory.CreateDirectory(platform.Paths.Root);
        Log = new FileLog(platform.Paths.Logs);
        Sites = new SiteStore(platform.Paths.Sites, platform.Secrets);
        Ui = ui ?? new AvaloniaUiDispatcher();
        Time = time ?? TimeProvider.System;
        Dialogs = new MobileDialogService(Ui);
        Shell = new ShellViewModel(Dialogs, platform);
        _connect = connect ?? ((host, port, pin) =>
            new ScreenClient(host, port, pin, new DialogCertificateTrust(Dialogs), platform.DeviceKey, DeviceName, wantAudio: true));
        SitesPage = new SitesViewModel(Sites, Dialogs, ViewScreen, pushAvailable: false);
        Ticker = ticker ?? new AvaloniaTicker();
        FilesPage = new FilesViewModel(Sites, Dialogs, Ticker, () => new AppSettings(), PhoneFiles, platform.Storage, () => null, Ui);
        KeepAlive = new TransferKeepAlive(platform.KeepAlive, Time);
        Ticker.Tick += () =>
        {
            var (running, done, total) = FilesPage.Activity();
            KeepAlive.Update(running, done, total);
        };
        SitesPage.ConnectRequested += site =>
        {
            Shell.Tab = MobileTab.Files;
            _ = FilesPage.OpenSiteAsync(site);
        };
        Shell.SitesPage = SitesPage;
        Shell.FilesPage = FilesPage;
        Shell.FilesBack = FilesPage;
        Shell.QueuePage = FilesPage.Queue;
    }

    /// <summary>Phone storage now: the granted folders (Task 11 adds All-files roots and caching).</summary>
    public CompositeFileSystem PhoneFiles() => new([.. Platform.Storage.PersistedTrees().Select(t =>
        new FsRoot(PhonePaths.SafScheme + t.Key, t.Name, new SafFileSystem(PhonePaths.SafScheme + t.Key, t.Uri, Platform.Storage.Documents, t.Name)))]);

    public IPlatform Platform { get; }
    public ILog Log { get; }
    public SiteStore Sites { get; }
    public IUiDispatcher Ui { get; }
    public TimeProvider Time { get; }
    public MobileDialogService Dialogs { get; }
    public ShellViewModel Shell { get; }
    public SitesViewModel SitesPage { get; }
    public FilesViewModel FilesPage { get; }
    public ITicker Ticker { get; }
    public TransferKeepAlive KeepAlive { get; }

    /// <summary>The name hosts see when this phone asks to view their screen.</summary>
    public string DeviceName => Platform.DefaultDeviceName;

    public MainView CreateMainView() => new() { DataContext = Shell };

    /// <summary>Opens the full-screen viewer for a site (the shell turns on rotation and full screen, and back off on close).
    /// Pins and mute go to the site through <paramref name="savePin"/> / <paramref name="saveMuted"/>.</summary>
    public void ViewScreen(ScreenViewerTarget target, Action<string> savePin, Action<bool> saveMuted)
    {
        var viewer = new ScreenViewerViewModel(target, pin => _connect(target.Host, target.Port, pin), Platform.Decoder, Dialogs, Ui,
            savePin, Time, saveMuted, Platform.Audio, Log);
        _ = Shell.OpenViewerAsync(viewer);
    }
}
