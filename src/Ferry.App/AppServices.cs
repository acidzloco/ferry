using System.Text.Json;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.App;

/// <summary>Composition root: stores, settings and view models for one running app. Platform heads supply the platform bits.</summary>
public sealed class AppServices
{
    private readonly SettingsStore _settingsStore;
    private IStartupRegistration _startup = NoStartup.Instance;

    private AppServices(AppPaths paths, AppSettings settings, SettingsStore store, MainViewModel main, ILog log)
    {
        Log = log;
        Paths = paths;
        Settings = settings;
        _settingsStore = store;
        Main = main;
    }

    public AppPaths Paths { get; }
    public AppSettings Settings { get; }
    public MainViewModel Main { get; }
    public ILog Log { get; }

    /// <summary>LAN discovery (mDNS <c>_ferry._tcp</c>): announces this PC and lists other Ferry hosts. Null in tests that
    /// build view models directly.</summary>
    public LanDiscovery? Discovery { get; private set; }
    /// <summary>Files dropped on a device.</summary>
    internal DeviceSender? Sender { get; private init; }
    /// <summary>Last-seen screens, in memory only.</summary>
    internal LastScreens? LastScreens { get; private init; }

    /// <summary>Test hook: an extra step run during shutdown.</summary>
    internal Func<Task>? ExtraShutdownStep { get; set; }

    public static TimeSpan ShutdownBudget { get; } = TimeSpan.FromSeconds(5);

    public static AppServices Create(AppPaths paths, ISecretStore secrets, IUiDispatcher ui, ITicker ticker, IDialogService dialogs, Action<string> applyTheme, ILog? log = null,
        IStartupRegistration? startup = null, NetworkTrust? trust = null, Func<Ferry.Screen.Host.IScreenSource>? screenSource = null,
        Func<IReadOnlyList<string>>? monitors = null, Func<Ferry.Screen.Viewer.IScreenDecoder>? decoder = null,
        Action<ScreenViewerViewModel>? showViewer = null, IAppLauncher? launcher = null, MachineInfo? machine = null,
        Func<Ferry.Screen.Host.IAudioSource>? audioSource = null, Func<Ferry.Screen.Viewer.IAudioOutput>? audioOutput = null,
        Func<string, int, CancellationToken, Task<Ferry.Core.Push.PreflightResult>>? pushPreflight = null,
        Func<Func<Stream, int, CancellationToken, Task>, IAsyncDisposable>? createMcpPipe = null,
        Ferry.Core.Ai.IProcessInfo? processes = null, TimeProvider? time = null, string? mcpShimPath = null,
        Func<IReadOnlyList<Ferry.Screen.Protocol.MonitorEntry>>? monitorEntries = null,
        Func<Ferry.Screen.Host.IInputInjector>? inputInjector = null, Ferry.Screen.Host.IHostInputGuard? inputGuard = null,
        Func<Ferry.Core.Discovery.IMdnsTransport>? discoveryTransport = null,
        Func<string, int, CancellationToken, Task<bool>>? presenceProbe = null, IFirewall? firewall = null,
        Action<Func<AddDeviceViewModel>>? showAddDevice = null,
        Func<IReadOnlyList<Ferry.Screen.Protocol.CaptureSource>>? windowSources = null)
    {
        time ??= TimeProvider.System;
        log ??= new FileLog(paths.Logs);
        startup ??= NoStartup.Instance;
        Directory.CreateDirectory(paths.Root);
        var store = new SettingsStore(paths.Settings);
        var settings = store.Load();
        applyTheme(settings.Theme);
        var sites = LoadOrReset(paths.Sites, p => new SiteStore(p, secrets));
        // This device's remote-screen identity (P-256; private key in the DPAPI secret store), made on first use.
        var identity = new Lazy<Ferry.Screen.Auth.DeviceIdentity>(() => Ferry.Screen.Auth.DeviceIdentity.LoadOrCreate(secrets));
        var users = LoadOrReset(paths.Users, p => new UserStore(p));
        AppServices? self = null;
        void Save(AppSettings s) => self?._settingsStore.Save(s);
        // One connection at a time per PS5, shared by Browse, its queue and Push.
        var leases = new Ferry.Core.Push.SiteLeaseRegistry();
        // Where something is being written: shared by Browse, Push and AI helpers, so two never write one file.
        var locks = new Ferry.Core.Ai.DestinationLocks();
        var push = new PushHub(sites, leases, paths, sites.Resolve, TimeProvider.System, preflight: pushPreflight, locks: locks);
        push.Log += line => log.Info(line);
        var writeLog = new WriteLog(paths.ServerWrites); // the FTP server's and the AI helpers' writes, one file
        // The Logbook: who connected, when and which files moved — kept on this PC, size-limited, never secrets.
        var logbook = new Ferry.Core.Logs.Logbook(paths.Logbook, time: time);
        var recorder = new LogbookRecorder(logbook, time);
        var logbookVm = new LogbookViewModel(logbook, ui, dialogs, time);
        recorder.EntryAdded += logbookVm.EntryAdded;
        string DeviceName(ConnectionViewModel connection) =>
            connection.SiteId is { } siteId && sites.Sites.FirstOrDefault(s => s.Id == siteId) is { Name.Length: > 0 } site
                ? site.Name
                : connection.Title;
        var serverVm = new ServerViewModel(paths, () => settings, Save, users, ui, dialogs, startup, trust, () => sites.Sites, writeLog);
        serverVm.ServerChanged += server => { if (server != null) recorder.Attach(server); };
        BrowseViewModel? browse = null;
        var ai = new AiHelpersService(paths, () => settings, Save, sites, leases, locks, new DialogAiApprover(dialogs, ui), processes,
            createMcpPipe, () => new Ferry.Core.Ai.AiServerStatus(serverVm.IsRunning, serverVm.IsRunning ? serverVm.ActualPort : 0, serverVm.Sessions.Count),
            () => browse?.Queue.ActiveCount ?? 0, ui, time, writeLog, mcpShimPath);
        browse = new BrowseViewModel(sites, dialogs, ticker, () => settings, leases, ui, push, locks, ai.Connections);
        recorder.Watch(browse.Connection, DeviceName); // the owner's own transfers (Browse)
        // Files dropped on a device: a connection and queue of their own, so Browse stays where it is.
        var sender = new DeviceSender(sites, () =>
        {
            var connection = new ConnectionViewModel(sites, dialogs, () => settings, leases, ui: ui, locks: locks);
            recorder.Watch(connection, DeviceName); // a drop's own queue is followed the same way, and let go with it
            return connection;
        }, push, dialogs);
        browse.Queue.AttachSender(sender);
        serverVm.ServerChanged += push.AttachServer;
        // LAN discovery: this PC announces itself as _ferry._tcp and watches the LAN for other Ferry hosts.
        var machineInfo = machine ?? MachineInfo.Detect();
        var screenShared = settings.Screen.Mode != Ferry.Screen.Host.ScreenMode.Off;
        var discovery = new LanDiscovery(
            LanDiscovery.Advertisement(machineInfo.Name,
                machineInfo.LanIp is { } lan && System.Net.IPAddress.TryParse(lan, out var lanAddr) ? [lanAddr] : [],
                settings.Server.Port, screenShared ? settings.Screen.Port : 0, identity.Value.Id),
            time, discoveryTransport);
        var lastScreens = new LastScreens(time ?? TimeProvider.System, sites);
        var screenVm = new RemoteScreenViewModel(paths, () => settings, Save, users, ui, dialogs, log, screenSource, monitors, trust, ticker,
            audioSource: audioSource, monitorEntries: monitorEntries, inputInjector: inputInjector, inputGuard: inputGuard, windowSources: windowSources);
        screenVm.ServerChanged += server => { if (server != null) recorder.Attach(server); };
        var pairing = new PairingContext
        {
            Name = () => machineInfo.Name, Users = users, Allowed = screenVm.Allowed, Paired = new PairedDevices(paths.Paired, users, screenVm.Allowed),
            Sites = sites, Key = () => identity.Value, Certificate = () => CertificateProvider.LoadOrCreate(paths.Certificate), Trust = trust,
            Discovery = discovery, Firewall = firewall, Time = time ?? TimeProvider.System,
        };
        var main = new MainViewModel(
            browse,
            serverVm,
            new SitesViewModel(sites, dialogs, decoder == null || showViewer == null ? null : (target, savePin, saveMuted, saveVolume) =>
            {
                var trust = new DialogCertificateTrust(dialogs);
                showViewer(new ScreenViewerViewModel(target,
                    pin => new Ferry.Screen.Viewer.ScreenClient(target.Host, target.Port, pin, trust, identity.Value, Environment.MachineName,
                        wantAudio: audioOutput != null, wantMonitors: true, wantControl: true, otherHosts: target.OtherHosts, wantWindows: true),
                    decoder, dialogs, ui, savePin, saveMuted: saveMuted, createAudio: audioOutput, log: log, saveVolume: saveVolume,
                    keepLast: frame => { if (target.SiteId is { } id) lastScreens.Put(id, frame); }));
            }, ai.Connections.DropSiteAsync, discovery: discovery, ui: ui),
            new SettingsViewModel(() => settings, Save, applyTheme, ai.IsAvailable ? ai : null, dialogs, path => OpenLog(launcher, path),
                new PairedDevicesViewModel(pairing, dialogs, ui)),
            screenVm,
            m => new OverviewViewModel(m, launcher ?? NoAppLauncher.Instance, machineInfo, ui, () => settings, Save, ticker, discovery, presenceProbe, time, sender.SendAsync, lastScreens,
                new OverviewMapStore(paths), dialogs, pairing.Paired, new TailscalePeers()),
            push, ai.IsAvailable ? ai : null, logbookVm);
        var sitesVm = main.Sites!;
        void ByHand()
        {
            main.Go("sites");
            _ = sitesVm.AddCommand.ExecuteAsync(null);
        }
        AddDeviceViewModel AddDevice() => new(pairing, serverVm, screenVm, ui, dialogs, ticker, sitesVm.Reload, ByHand);
        if (showAddDevice != null) sitesVm.OpenPairing = () => showAddDevice(AddDevice);
        self = new AppServices(paths, settings, store, main, log) { _startup = startup, Discovery = discovery, Sender = sender, LastScreens = lastScreens };
        return self;
    }

    /// <summary>Opens the AI helpers log (made empty first if nothing was logged yet).</summary>
    private static void OpenLog(IAppLauncher? launcher, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path)) File.WriteAllText(path, "");
            (launcher ?? NoAppLauncher.Instance).Launch(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>A damaged file is kept as *.bad and the app starts with an empty list instead of crashing.</summary>
    private static T LoadOrReset<T>(string path, Func<string, T> load)
    {
        try
        {
            return load(path);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            File.Move(path, path + ".bad", overwrite: true);
            return load(path);
        }
    }

    /// <summary>
    /// After launch: repair the sign-in registration, open the last local folder, start the server if asked
    /// (a tray launch at sign-in starts it whenever a user exists). Returns whether the window should be shown.
    /// </summary>
    public async Task<bool> StartAsync(bool trayLaunch = false)
    {
        try { _startup.Apply(Settings.StartWithWindows); }
        catch (Exception e) { Log.Error("start with Windows: could not repair the registration", e); }
        var browse = Main.Browse!;
        var start = Settings.LastLocalPath is { } last && Directory.Exists(last)
            ? last
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!await browse.Local.NavigateAsync(start)) await browse.Local.NavigateAsync("");
        var server = Main.Server!;
        if (trayLaunch && server.Users.Count > 0) await server.StartCommand.ExecuteAsync(null);
        else await server.AutoStartAsync();
        await Main.Screen!.StartAsync(); // listens again only if the saved mode is not Off
        if (Main.Ai is { } ai) await ai.StartAsync(); // the pipe comes back only if AI helpers were on
        try
        {
            Discovery?.Start(); // best effort: no multicast on this network just means no discovery
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or InvalidOperationException or PlatformNotSupportedException)
        {
            Log.Error("LAN discovery could not start (the app runs without it)", e);
        }
        Log.Info(trayLaunch ? $"Ferry started in the tray (server {(server.IsRunning ? "on" : "off")})" : "Ferry started");
        if (trayLaunch && !server.IsRunning)
        {
            Main.Go("server");
            server.Error ??= "Add a user so the server can start (Ferry was started with Windows).";
        }
        return !(trayLaunch && server.IsRunning);
    }

    /// <summary>On exit: remember folders, pause transfers, stop the server. Bounded by <paramref name="budget"/>; never throws.</summary>
    public async Task ShutdownAsync(TimeSpan? budget = null)
    {
        var deadline = DateTime.UtcNow + (budget ?? ShutdownBudget);
        TimeSpan Left() => deadline - DateTime.UtcNow is var t && t > TimeSpan.Zero ? t : TimeSpan.Zero;
        var browse = Main.Browse!;
        await Bounded.RunAsync("save settings", () => { SaveSettings(); return Task.CompletedTask; }, Left(), Log);
        if (browse.Connection.IsConnected)
            await Bounded.RunAsync("disconnect", () => browse.DisconnectCommand.ExecuteAsync(null), Left(), Log);
        if (Sender is { } sender) await Bounded.RunAsync("stop sending", () => sender.DisposeAsync().AsTask(), Left(), Log);
        if (ExtraShutdownStep is { } extra) await Bounded.RunAsync("extra step", extra, Left(), Log);
        // Push pauses its file (resumed with APPE next start) and lets go of each PS5.
        Main.Overview?.DevicePresence.Dispose();
        if (Discovery != null) await Bounded.RunAsync("stop discovery", () => { Discovery.Dispose(); return Task.CompletedTask; }, Left(), Log);
        if (Main.Ai is { } ai) await Bounded.RunAsync("stop AI helpers", () => ai.DisposeAsync().AsTask(), Left(), Log);
        if (Main.Push is { } push) await Bounded.RunAsync("stop push", () => push.DisposeAsync().AsTask(), Left(), Log);
        await Bounded.RunAsync("stop server", () => Main.Server!.DisposeAsync().AsTask(), Left(), Log);
        await Bounded.RunAsync("stop remote screen", () => Main.Screen!.DisposeAsync().AsTask(), Left(), Log);
        // The Logbook writes what is queued and lets go; bounded, so a stuck disk can't hold up closing.
        Main.Logbook?.Dispose();
        Log.Info("Ferry closed");
    }

    /// <summary>Windows is signing out or shutting down: save and stop the listener quickly, on this thread. Never throws.</summary>
    public void ShutdownForSessionEnd()
    {
        try { SaveSettings(); }
        catch (Exception e) { Log.Error("save settings (session end) failed", e); }
        try { Discovery?.Dispose(); }
        catch (Exception e) { Log.Error("stop discovery (session end) failed", e); }
        try { Main.Server!.StopNow(TimeSpan.FromSeconds(2)); }
        catch (Exception e) { Log.Error("stop server (session end) failed", e); }
        try { Main.Screen!.StopNow(TimeSpan.FromSeconds(1)); }
        catch (Exception e) { Log.Error("stop remote screen (session end) failed", e); }
        Log.Info("Ferry closed for Windows sign-out/shutdown");
    }

    public void SaveSettings()
    {
        var browse = Main.Browse!;
        Settings.LastLocalPath = browse.Local.Path.Length > 0 ? browse.Local.Path : Settings.LastLocalPath;
        _settingsStore.Save(Settings);
    }
}
