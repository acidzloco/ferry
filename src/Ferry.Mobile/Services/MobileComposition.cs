using Ferry.Core.Push;
using Ferry.Core.Ai;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Discovery;
using Ferry.Core.Server;
using Ferry.Screen.Auth;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Services;

/// <summary>The phone app's composition: stores, log and view models built over what the head supplies.</summary>
public sealed class MobileComposition
{
    private readonly Func<string, int, string?, IScreenConnection>? _connect;

    /// <summary>The phone's viewer connection: sound and the monitor picker, plus input control only when the user opted in.</summary>
    public static ScreenClient CreateScreenClient(IPlatform platform, IDialogService dialogs, string deviceName, string host, int port, string? pin, bool wantControl = false,
        IReadOnlyList<string>? otherHosts = null) =>
        new(host, port, pin, new DialogCertificateTrust(dialogs), platform.DeviceKey, deviceName, wantAudio: true, wantMonitors: true, wantControl: wantControl, otherHosts: otherHosts, wantWindows: true);

    /// <param name="connect">Opens a remote-screen connection (host, port, pin); tests pass a fake. Default: a real
    /// <see cref="ScreenClient"/> signed with the phone's Keystore key, asking for sound.</param>
    /// <param name="discoveryTransport">mDNS transport for LAN discovery (tests pass an in-memory one).</param>
    /// <param name="hostPort">Port for "Share from this phone" (tests pass 0 for any free port).</param>
    /// <param name="screenPort">Port for "Share this phone's screen" (tests pass 0 for any free port).</param>
    public MobileComposition(IPlatform platform, IUiDispatcher? ui = null, TimeProvider? time = null,
        Func<string, int, string?, IScreenConnection>? connect = null, ITicker? ticker = null,
        Func<IMdnsTransport>? discoveryTransport = null, int? hostPort = null, int? screenPort = null,
        Func<string, int, CancellationToken, Task<bool>>? probe = null)
    {
        Platform = platform;
        Directory.CreateDirectory(platform.Paths.Root);
        Log = platform.CreateLog() ?? new FileLog(platform.Paths.Logs);
        Sites = new SiteStore(platform.Paths.Sites, platform.Secrets);
        LastScreens = new LastScreens(time ?? TimeProvider.System, Sites);
        Ui = ui ?? new AvaloniaUiDispatcher();
        Time = time ?? TimeProvider.System;
        Dialogs = new MobileDialogService(Ui);
        Shell = new ShellViewModel(Dialogs, platform);
        _settingsPath = Path.Combine(platform.Paths.Root, MobileSettings.FileName);
        Settings = MobileSettings.Load(_settingsPath);
        _connect = connect;
        Discovery = new LanDiscovery(null, Time, discoveryTransport, ownDeviceId: _ownDeviceId = OwnDeviceId(platform)); // browse only until the phone hosts
        Users = LoadUsers(platform.Paths.Users);
        var allowed = new AllowedDevices(Path.Combine(platform.Paths.Root, "screen-devices.json"));
        Pairing = new PairingContext
        {
            Name = () => DeviceName,
            Kind = SiteKind.Phone,
            Users = Users,
            Allowed = allowed,
            Paired = new PairedDevices(platform.Paths.Paired, Users, allowed),
            Sites = Sites,
            Key = () => platform.DeviceKey,
            Certificate = () => _certificate ??= CertificateProvider.LoadOrCreate(platform.Paths.Certificate),
            Discovery = Discovery,
            Time = Time,
        };
        Host = new PhoneHost(platform, platform.Paths, Log, () => DeviceName, Users, Time, hostPort ?? PhoneHost.DefaultPort);
        ScreenHost = new PhoneScreenHost(platform, platform.Paths, Log, Ui, Dialogs, Users, allowed, Time, screenPort ?? PhoneScreenHost.DefaultPort);
        Host.Changed += AnnouncePhone;
        ScreenHost.Changed += AnnouncePhone;
        PhoneStorage = new PhoneStorage(platform.Storage, () => Settings);
        PhoneStorage.Changed += () => UpdateSettings(PhoneStorage.Pruned);
        SitesPage = new SitesViewModel(Sites, Dialogs, ViewScreen, pushAvailable: false, launcher: platform.Launcher,
            discovery: Discovery, ui: Ui) { OpenPairing = OpenScan };
        Ticker = ticker ?? new AvaloniaTicker();
        var leases = new SiteLeaseRegistry();
        var locks = new DestinationLocks();
        Shared = new SharedFiles(new CurrentFileSystem(PhoneFiles));
        Sender = new DeviceSender(Sites, () => new ConnectionViewModel(Sites, Dialogs, () => new AppSettings(), leases, ui: Ui, locks: locks, local: Shared),
            null, Dialogs, Shared);
        FilesPage = new FilesViewModel(Sites, Dialogs, Ticker, () => new AppSettings(), PhoneFiles, platform.Storage,
            () => Settings.DefaultDownloadRoot, Ui, Sender, leases, locks);
        PhoneStorage.Changed += () => Ui.Post(FilesPage.OnStorageChanged);
        SettingsPage = new PhoneSettingsViewModel(this, LoadClip);
        KeepAlive = new TransferKeepAlive(platform.KeepAlive, Time);
        platform.KeepAlive.StoppedBySystem += () => Ui.Post(() =>
        {
            KeepAlive.OnStoppedBySystem();
            FilesPage.PauseActive();
        });
        Ticker.Tick += () =>
        {
            var (running, done, total) = FilesPage.Activity();
            KeepAlive.Update(running, done, total, Host.IsRunning && !ScreenHost.IsRunning && running == 0 ? "Ferry · sharing files from this phone" : null);
        };
        SitesPage.ConnectRequested += site =>
        {
            Shell.Tab = MobileTab.Files;
            _ = FilesPage.OpenSiteAsync(site);
        };
        HomePage = new HomeViewModel(DeviceName, SitesPage, FilesPage, () => Host.LiveSessions, Discovery, LastScreens,
            new OverviewMapStore(platform.Paths), Dialogs, Ticker, Ui, Time, probe);
        HomePage.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(HomeViewModel.IsMapOpen)) Shell.FullMap = HomePage.IsMapOpen ? HomePage : null; };
        void ShowsHome()
        {
            HomePage.IsPicking = Shell.IsForeground && (_sendTo != null || FilesPage.IsDragging);
            HomePage.IsActive = Shell is { IsForeground: true, Tab: MobileTab.Home, Overlay: null };
        }
        _picking = ShowsHome;
        Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ShellViewModel.IsForeground) or nameof(ShellViewModel.Tab) or nameof(ShellViewModel.Overlay)) ShowsHome();
        };
        FilesPage.Devices = HomePage.Targets;
        FilesPage.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FilesViewModel.IsDragging)) ShowsHome(); };
        Shell.IsWorking = () => FilesPage.Activity().Running > 0;
        Shell.HomePage = HomePage;
        Shell.HomeBack = HomePage;
        Shell.HomeTurned = HomePage.OnTurned;
        Shell.FilesPage = FilesPage;
        Shell.FilesBack = FilesPage;
        Shell.QueuePage = FilesPage.Queue;
        Shell.SettingsPage = SettingsPage;
        StartDiscovery();
        ShowsHome();
    }

    /// <summary>LAN discovery: the phone browses for Ferry hosts always, and announces itself while "Share this phone" runs.</summary>
    public LanDiscovery Discovery { get; }

    /// <summary>Sends files to a device from a drag in Files or from another app's Share.</summary>
    public DeviceSender Sender { get; }
    public SharedFiles Shared { get; }
    private readonly Action _picking;
    private SendToSheet? _sendTo;

    /// <summary>Another app shared files with Ferry: asks which device gets them. UI thread.</summary>
    public async Task ShareAsync(IReadOnlyList<SharedFile> files)
    {
        if (files.Count == 0)
        {
            await Dialogs.ShowErrorAsync("Nothing to send", "That share has no file Ferry can read.");
            return;
        }
        var paths = await Task.Run(() => Shared.Add(files));
        _sendTo?.Cancel(); // a newer share takes its place
        var sheet = _sendTo = new SendToSheet([.. paths.Select(Shared.FileName)], HomePage.Targets(), (id, ct) => Sender.SendAsync(id, paths, ct));
        _picking();
        var sent = await Dialogs.ShowSheetAsync(sheet);
        if (ReferenceEquals(_sendTo, sheet)) _sendTo = null;
        _picking();
        if (!sent) return;
        await Shell.CloseViewerAsync();
        HomePage.CloseMapCommand.Execute(null);
        Shell.Tab = MobileTab.Queue;
    }

    /// <summary>The accounts of this phone: the owner's one and those of paired devices.</summary>
    public UserStore Users { get; }
    public PairingContext Pairing { get; }
    private System.Security.Cryptography.X509Certificates.X509Certificate2? _certificate;

    /// <summary>A damaged account list must not keep Ferry from opening: it is set aside, and nobody can sign in until sharing is set up again.</summary>
    private UserStore LoadUsers(string path)
    {
        try { return new UserStore(path); }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error("The account list could not be read; starting with an empty one", e);
            try { File.Move(path, path + ".damaged", overwrite: true); }
            catch (Exception m) when (m is IOException or UnauthorizedAccessException) { File.Delete(path); }
            return new UserStore(path);
        }
    }

    /// <summary>What this phone can give a PC now.</summary>
    internal PhoneOffer PhoneOffer()
    {
        var tree = Settings.HostTreeKey is { } key ? Platform.Storage.PersistedTrees().FirstOrDefault(t => t.Key == key) : null;
        if (PhoneHost.TreeProblem(tree) != null) tree = null;
        return new PhoneOffer(tree != null ? PhonePaths.SafScheme + tree.Key : null, tree?.Name, Host.IsRunning ? Host.Port : PhoneHost.DefaultPort,
            Platform.CanShareScreen, ScreenHost.IsRunning, ScreenHost.IsRunning ? ScreenHost.Port : PhoneScreenHost.DefaultPort, Host.IsRunning);
    }

    /// <summary>"Scan to pair a PC".</summary>
    private void OpenScan()
    {
        var scan = new ScanViewModel(Pairing, Platform.Camera, PhoneOffer(), Ui, SitesPage.Reload, () => SitesPage.AddCommand.Execute(null),
            async () => await ScreenHost.StartAsync() ? null : ScreenHost.Error ?? "Screen sharing did not start.");
        _ = Shell.OpenScanAsync(scan);
    }

    /// <summary>"Share from this phone": the FTP server over one granted folder. Off until the owner starts it.</summary>
    public PhoneHost Host { get; }

    /// <summary>"Share this phone's screen" (Phase 1 view only). Off until the owner starts it and accepts the system prompt.</summary>
    public PhoneScreenHost ScreenHost { get; }

    private IDisposable? _multicast;
    private string? _ownDeviceId;

    private static string? OwnDeviceId(IPlatform platform)
    {
        try { return Ferry.Screen.Auth.DeviceId.Of(platform.DeviceKey.PublicKey); }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>One announcement for this phone: always announces presence while the app is open, plus any active FTP/screen port(s) (0 = off).</summary>
    private void AnnouncePhone()
    {
        try
        {
            var ftp = Host.IsRunning;
            var screen = ScreenHost.IsRunning;
            MdnsAdvertisement? ad = null;
            if (_ownDeviceId is { } id)
            {
                var name = DeviceName;
                var label = Ferry.Core.Discovery.FerryService.SanitizeLabel(name);
                var (_, lan) = Ferry.App.Services.MachineInfo.CurrentAddresses();
                System.Net.IPAddress[] addrs = lan != null && System.Net.IPAddress.TryParse(lan, out var a) ? [a] : [];
                ad = new MdnsAdvertisement(label, label.ToLowerInvariant(), addrs, (ushort)(ftp ? Host.Port : 0),
                    (ushort)(screen ? ScreenHost.Port : 0), id, name);
            }
            Discovery.Announce(ad);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or InvalidOperationException or NotSupportedException
                                       or System.Net.Sockets.SocketException)
        {
            Log.Error("mDNS announcement for the phone host failed", e);
        }
    }

    /// <summary>Best effort: no multicast on this network just means the found list stays empty.</summary>
    private void StartDiscovery()
    {
        try
        {
            _multicast = Platform.HoldMulticast();
            Discovery.Start();
            AnnouncePhone();
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or InvalidOperationException or PlatformNotSupportedException)
        {
            Log.Error("LAN discovery could not start (the app runs without it)", e);
        }
    }

    /// <summary>Phone storage now: granted folders, plus disk roots while All-files access is on.</summary>
    public CompositeFileSystem PhoneFiles() => PhoneStorage.Current();

    public MobileSettings Settings { get; private set; }
    private readonly string _settingsPath;
    private readonly Lock _settingsGate = new();

    public void UpdateSettings(Func<MobileSettings, MobileSettings> change)
    {
        lock (_settingsGate)
        {
            Settings = change(Settings);
            try { Settings.Save(_settingsPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Settings not saved", e); }
        }
    }

    private static byte[] LoadClip()
    {
        using var s = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Ferry.Mobile/Assets/check-clip.h264"));
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    public IPlatform Platform { get; }
    public ILog Log { get; }
    public SiteStore Sites { get; }
    public IUiDispatcher Ui { get; }
    public TimeProvider Time { get; }
    public MobileDialogService Dialogs { get; }
    public ShellViewModel Shell { get; }
    /// <summary>Last-seen screens for Home, in memory only.</summary>
    public LastScreens LastScreens { get; }
    /// <summary>The saved sites and their commands (shown on Home).</summary>
    public SitesViewModel SitesPage { get; }
    public HomeViewModel HomePage { get; }
    public FilesViewModel FilesPage { get; }
    public PhoneStorage PhoneStorage { get; }
    public PhoneSettingsViewModel SettingsPage { get; }
    public ITicker Ticker { get; }
    public TransferKeepAlive KeepAlive { get; }

    /// <summary>The name hosts see when this phone asks to view their screen.</summary>
    public string DeviceName => Settings.DeviceName ?? Platform.DefaultDeviceName;

    public MainView CreateMainView() => new() { DataContext = Shell };

    /// <summary>Opens the full-screen viewer for a site (the shell turns on rotation and full screen, and back off on close).
    /// Pins, mute and sound level go to the site through <paramref name="savePin"/> / <paramref name="saveMuted"/> /
    /// <paramref name="saveVolume"/>.</summary>
    public void ViewScreen(ScreenViewerTarget target, Action<string> savePin, Action<bool> saveMuted, Action<int> saveVolume)
    {
        var viewer = new ScreenViewerViewModel(target, pin => _connect?.Invoke(target.Host, target.Port, pin)
                ?? CreateScreenClient(Platform, Dialogs, DeviceName, target.Host, target.Port, pin, Settings.TouchControl, target.OtherHosts), Platform.Decoder, Dialogs, Ui,
            savePin, Time, saveMuted, Platform.Audio, Log, saveVolume,
            keepLast: frame => { if (target.SiteId is { } id) LastScreens.Put(id, frame); },
            preferNormalizedGrid: true);
        _ = Shell.OpenViewerAsync(viewer);
    }
}
