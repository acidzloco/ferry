using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.ViewModels;

/// <summary>The featured "This PC" card: real machine, real server and remote-screen state.</summary>
public sealed class ThisPcViewModel(MainViewModel main, MachineInfo machine) : ObservableObject
{
    private MachineInfo _machine = machine;

    public string Name => _machine.Name;
    public string Description => _machine.Gpu is { } gpu ? $"{_machine.Os} · {gpu}" : _machine.Os;
    public string Address => _machine.TailscaleIp is { } ts ? $"Tailscale {ts}" : _machine.LanIp is { } lan ? $"LAN {lan}" : "No network";

    /// <summary>The network changed (Wi-Fi up, Tailscale down, another network): show the new addresses. UI thread.</summary>
    public void SetAddresses(string? tailscaleIp, string? lanIp)
    {
        _machine = _machine with { TailscaleIp = tailscaleIp, LanIp = lanIp };
        OnPropertyChanged(nameof(Address));
    }

    public bool IsServerOn => main.Server?.IsRunning == true;
    public string ServerText => main.Server is { IsRunning: true } s ? $"Server on · {s.ActualPort}" : "Server off";

    public bool IsScreenOn => main.Screen?.IsListening == true;
    public string ScreenText => main.Screen switch
    {
        { IsSharing: true } s => $"{s.SessionDevice} is viewing",
        { IsListening: true } s => $"Remote screen on · {s.ActualPort}",
        _ => "Remote screen off",
    };

    internal void Changed() => OnPropertyChanged(string.Empty);
}

/// <summary>One saved site as a device card.</summary>
public sealed partial class DeviceCardViewModel : ObservableObject
{
    /// <summary>The page's commands (menus open in a popup, where the page can't be found by walking up).</summary>
    public OverviewViewModel Owner { get; }

    internal DeviceCardViewModel(OverviewViewModel owner, Site site, bool canViewScreen, LaunchApp? play, string? playPath, string? rustDeskPath = null,
        IReadOnlyList<PlayOptionViewModel>? playOptions = null, bool isPairedOnly = false,
        string? shipLabel = null, IReadOnlyList<ShipOptionViewModel>? shipOptions = null)
    {
        Owner = owner;
        Site = site;
        CanViewScreen = canViewScreen;
        PlayApp = play;
        PlayPath = playPath;
        RustDeskPath = rustDeskPath;
        PlayOptions = playOptions ?? [];
        IsPairedOnly = isPairedOnly;
        ShipLabel = shipLabel ?? "";
        ShipOptions = shipOptions ?? [];
    }

    public string ShipLabel { get; }
    public IReadOnlyList<ShipOptionViewModel> ShipOptions { get; }
    public bool HasShipMenu => ShipOptions.Count > 1;
    public bool HasMoreMenu => CanOpenFiles || HasShipMenu;

    public Site Site { get; }
    public bool IsPairedOnly { get; }
    public bool CanOpenFiles => !IsPairedOnly;
    public string Name => Site.Name;
    public SiteKind Kind => Site.Kind;
    public string Subtitle => IsPairedOnly ? "Paired device" : Site.ProfileWithoutSecret.Protocol switch
    {
        Protocol.Ftp => "FTP",
        Protocol.FtpsExplicit => "FTPS",
        Protocol.FtpsImplicit => "FTPS (implicit)",
        _ => "SFTP",
    };
    public string Address => IsPairedOnly ? "Paired" : $"{Site.ProfileWithoutSecret.Host}:{Site.ProfileWithoutSecret.Port}";
    public bool CanViewScreen { get; }

    public bool IsPc => Kind == SiteKind.PC;
    public bool IsPs5 => Kind == SiteKind.PS5;
    public bool IsPhone => Kind == SiteKind.Phone;

    /// <summary>A small outline drawing of the device kind (Ferry's own, 24x24 units).</summary>
    public Avalonia.Media.Geometry Glyph => GlyphOf(Kind);
    public static Avalonia.Media.Geometry GlyphOf(SiteKind kind) => Avalonia.Media.Geometry.Parse(kind switch
    {
        SiteKind.PC => "M3,4 H21 V16 H3 Z M9,20 H15 M12,16 V20",
        SiteKind.PS5 => "M7,8 H17 A4,4 0 0 1 21,12 V14 A3,3 0 0 1 15.5,15.6 L14.5,14 H9.5 L8.5,15.6 A3,3 0 0 1 3,14 V12 A4,4 0 0 1 7,8 Z M7,11 V13 M6,12 H8",
        SiteKind.Phone => "M8,2 H16 A2,2 0 0 1 18,4 V20 A2,2 0 0 1 16,22 H8 A2,2 0 0 1 6,20 V4 A2,2 0 0 1 8,2 Z M11,18 H13",
        _ => "M4,5 H20 V19 H4 Z M4,9 H20",
    });

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(IsOnline))] public partial Presence Presence { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(HasProgress), nameof(Percent), nameof(SpeedText), nameof(IsMoving))]
    public partial DeviceActivity Activity { get; set; } = DeviceActivity.None;

    public bool IsOnline => Presence == Presence.Connected;
    /// <summary>What it is doing, or else whether it is there.</summary>
    public string StatusText => IsPairedOnly && !IsOnline && Activity.Text.Length == 0
        ? "Paired · not connected"
        : StatusOf(Activity, Presence);
    public static string StatusOf(DeviceActivity activity, Presence presence) => activity.Text.Length > 0 ? activity.Text : presence switch
    {
        Presence.Connected => "Connected",
        Presence.Offline => "Not answering",
        _ => "Saved · not connected",
    };
    /// <summary>Its screen when it was last viewed (memory only), and "Seen 12 min ago".</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPicture))] public partial Avalonia.Media.Imaging.Bitmap? Picture { get; set; }
    [ObservableProperty] public partial string? SeenText { get; set; }
    public bool HasPicture => Picture != null;
    internal DateTimeOffset SeenAt { get; set; }

    public bool IsMoving => Activity.Running > 0;
    public bool HasProgress => Activity.Progress != null;
    public double Percent => (Activity.Progress ?? 0) * 100;
    public string SpeedText => Activity.BytesPerSecond >= 1 ? Format.Speed(Activity.BytesPerSecond) : "";

    /// <summary>The device's picture or port was clicked: its screen when it has one, else its files.</summary>
    [RelayCommand]
    private void Open() => (CanViewScreen ? Owner.ViewScreenCommand : Owner.FilesCommand).Execute(this);

    internal LaunchApp? PlayApp { get; }
    internal string? PlayPath { get; }
    internal string? RustDeskPath { get; }
    public bool HasRustDesk => RustDeskPath != null;
    public bool HasPlay => PlayApp != null;
    public bool CanPlay => PlayPath != null;
    /// <summary>The installed PS5 remote-play apps to choose from; empty when there is nothing to choose (0 or 1
    /// installed), so the card shows the plain Play button only.</summary>
    public IReadOnlyList<PlayOptionViewModel> PlayOptions { get; }
    public bool HasPlayMenu => PlayOptions.Count > 1;
    // ---------------------------------------------------------------- PS5 push

    private bool _settingPush;

    /// <summary>This PS5 has a staging folder, so the card shows its push line and controls.</summary>
    [ObservableProperty] public partial bool HasPush { get; set; }
    /// <summary>"3 waiting · pushing x.pkg 34%", "All sent", "PS5 offline — 3 waiting", "Push off", …</summary>
    [ObservableProperty] public partial string? PushLine { get; set; }
    [ObservableProperty] public partial bool PushOn { get; set; }
    /// <summary>Uploads to Ferry's server that stopped part-way: held until they finish or "Push anyway".</summary>
    public ObservableCollection<HeldFileViewModel> Held { get; } = [];
    [ObservableProperty] public partial bool HasHeld { get; set; }

    internal Action<bool>? PushToggled;

    partial void OnPushOnChanged(bool value)
    {
        if (!_settingPush) PushToggled?.Invoke(value);
    }

    internal void ShowPush(PushService? service)
    {
        HasPush = service != null;
        PushLine = service?.StatusText;
        _settingPush = true;
        PushOn = service != null && service.Status != PushStatus.Off; // toggled in place: the service knows
        _settingPush = false;
        var held = service?.Held.Select(h => h.RelativePath).ToList() ?? [];
        if (!held.SequenceEqual(Held.Select(h => h.Name)))
        {
            Held.Clear();
            foreach (var rel in held) Held.Add(new HeldFileViewModel(this, rel));
        }
        HasHeld = Held.Count > 0;
    }

    public string PlayTooltip => (PlayApp, PlayPath) switch
    {
        (null, _) => "",
        (LaunchApp.Moonlight, null) => "Moonlight is not installed",
        (LaunchApp.Moonlight, _) => "Play with Moonlight",
        (_, null) => "chiaki-ng, Orbit Play, PXPlay or PS Remote Play is not installed",
        (LaunchApp.ChiakiNg, _) => "Play with chiaki-ng",
        (LaunchApp.OrbitPlay, _) => "Play with Orbit Play",
        (LaunchApp.PxPlay, _) => "Play with PXPlay",
        _ => "Play with PS Remote Play",
    };
}

/// <summary>One entry of a PS5 card's launcher menu: picking it saves the choice and starts nothing (Play starts it).</summary>
public sealed partial class PlayOptionViewModel(LaunchApp app, string path, bool isCurrent, Action<LaunchApp> choose)
{
    public LaunchApp App { get; } = app;
    public string Path { get; } = path;
    public bool IsCurrent { get; } = isCurrent;
    /// <summary>"chiaki-ng", "Orbit Play", … with a check mark on the current one.</summary>
    public string Text => (IsCurrent ? "✓ " : "") + Label;
    public string Label => App switch
    {
        LaunchApp.ChiakiNg => "chiaki-ng",
        LaunchApp.OrbitPlay => "Orbit Play",
        LaunchApp.PxPlay => "PXPlay",
        LaunchApp.Moonlight => "Moonlight",
        LaunchApp.RustDesk => "RustDesk",
        _ => "PS Remote Play",
    };

    [RelayCommand]
    private void Choose() => choose(App);
}

/// <summary>One selectable ship class in a device card's menu.</summary>
public sealed partial class ShipOptionViewModel(string shipId, string label, bool isCurrent, Action<string> choose)
{
    public string ShipId { get; } = shipId;
    public string Label { get; } = label;
    public bool IsCurrent { get; } = isCurrent;
    public string Text => (IsCurrent ? "✓ " : "") + Label;

    [RelayCommand]
    private void Choose() => choose(ShipId);
}

/// <summary>A staged file held back because its upload to Ferry's server stopped part-way.</summary>
public sealed class HeldFileViewModel(DeviceCardViewModel card, string name)
{
    public DeviceCardViewModel Card { get; } = card;
    public string Name { get; } = name;
}

/// <summary>The Overview page: this PC, saved devices, and where to go next. No invented online states.</summary>
public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly IAppLauncher _launcher;
    private readonly IUiDispatcher? _ui;
    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private readonly PairedDevices? _paired;
    private readonly LanDiscovery? _discovery;
    private readonly TailscalePeers? _tailscale;
    private readonly OverviewMapStore? _mapStore;

    // The menu lists these (Orbit Play next to chiaki-ng); Auto picks in Ps5AutoOrder, where Orbit Play is last:
    // it is a beta client, so it is opt-in only and used automatically just when nothing else is installed.
    private static readonly LaunchApp[] Ps5LauncherOrder = [LaunchApp.ChiakiNg, LaunchApp.OrbitPlay, LaunchApp.PxPlay, LaunchApp.PsRemotePlay];
    private static readonly LaunchApp[] Ps5AutoOrder = [LaunchApp.ChiakiNg, LaunchApp.PxPlay, LaunchApp.PsRemotePlay, LaunchApp.OrbitPlay];

    /// <param name="ticker">Moves the map; null = it changes only with <see cref="Refresh"/> (tests).</param>
    /// <param name="discovery">Ferry hosts seen on the LAN count as connected.</param>
    /// <param name="probe">The "is it there" check (tests pass a fake: no network).</param>
    public OverviewViewModel(MainViewModel main, IAppLauncher launcher, MachineInfo machine, IUiDispatcher? ui = null,
        Func<AppSettings>? settings = null, Action<AppSettings>? save = null, ITicker? ticker = null, LanDiscovery? discovery = null,
        Func<string, int, CancellationToken, Task<bool>>? probe = null, TimeProvider? time = null,
        Func<Guid, IReadOnlyList<string>, CancellationToken, Task<SendResult>>? send = null, LastScreens? lastScreens = null,
        OverviewMapStore? mapStore = null, IDialogService? dialogs = null, PairedDevices? paired = null, TailscalePeers? tailscale = null)
    {
        _send = send;
        _paired = paired;
        _discovery = discovery;
        _tailscale = tailscale;
        _mapStore = mapStore;
        if (tailscale != null)
        {
            tailscale.Changed += OnPresenceChanged;
            tailscale.RefreshInBackground();
        }
        if (paired != null) paired.Changed += () => { if (_ui == null) Refresh(); else _ui.Post(Refresh); };
        _time = time ?? TimeProvider.System;
        _lastScreens = lastScreens;
        if (lastScreens != null) lastScreens.Changed += _ => OnPresenceChanged(); // any thread
        _main = main;
        _launcher = launcher;
        _ui = ui;
        _settings = settings ?? (() => new AppSettings());
        _save = save ?? (_ => { });
        if (main.Push != null) main.Push.Changed += OnPushChanged; // any thread
        ThisPc = new ThisPcViewModel(main, machine);
        IReadOnlyList<Site> Saved() => _saved;
        DevicePresence = new DevicePresence(Saved, InUse, PushSees, () => discovery?.Hosts ?? [], time ?? TimeProvider.System, probe);
        _saved = SavedSites();
        ticker ??= new NoTicker();
        Map = new MapViewModel(machine.Name, false, Saved, () => _main.Browse?.Queue.LiveItems() ?? [],
            () => _main.Server?.LiveSessions ?? [], PresenceOf, ticker, mapStore,
            () => [.. Devices.Where(d => d.IsPairedOnly).Select(d => (d.Site.Id, d.Name, d.Kind, d.IsOnline))]);
        if (mapStore != null)
        {
            Edit = new MapEditViewModel(mapStore, Map, dialogs);
            Map.IsEditing = () => Edit.IsEditing;
        }
        ticker.Tick += UpdateDevices;
        DevicePresence.Changed += OnPresenceChanged;
        if (discovery != null) discovery.Changed += OnPresenceChanged;
        if (main.Server != null) main.Server.PropertyChanged += (_, _) => ThisPc.Changed();
        if (main.Screen != null) main.Screen.PropertyChanged += (_, _) => ThisPc.Changed();
        if (main.Sites != null) main.Sites.Sites.CollectionChanged += (_, _) => Refresh();
        if (main.Browse != null) main.Browse.Connection.PropertyChanged += OnConnectionChanged;
        if (main.Ai != null) main.Ai.Changed += () =>
        {
            OnPropertyChanged(nameof(IsAiOn));
            OnPropertyChanged(nameof(AiTitle));
            OnPropertyChanged(nameof(AiText));
            OnPropertyChanged(nameof(AiSettingsText));
        };
        Refresh();
    }

    // ---- last-seen screens ----

    private readonly TimeProvider _time;
    private readonly LastScreens? _lastScreens;

    /// <summary>A device got or lost its last-seen picture.</summary>
    public event Action? PicturesChanged;

    /// <summary>The devices with a picture, newest first (not a PS5: it keeps its drawing).</summary>
    public IEnumerable<DeviceCardViewModel> WithPicture => Devices.Where(d => d.HasPicture).OrderByDescending(d => d.SeenAt);

    private bool ShowPicture(DeviceCardViewModel card)
    {
        var seen = card.IsPs5 ? null : _lastScreens?.Get(card.Site.Id);
        var changed = !ReferenceEquals(card.Picture, seen?.Picture);
        card.Picture = seen?.Picture;
        card.SeenAt = seen?.At ?? default;
        card.SeenText = seen is { } s ? $"Seen {LastScreens.Age(_time.GetUtcNow() - s.At)}" : null;
        return changed;
    }

    // ---- AI helpers card ----

    public bool IsAiOn => _main.Ai?.Enabled == true;

    public string AiTitle => IsAiOn ? $"AI helpers on — {_main.Ai!.ConnectedCount} connected" : "AI helpers are off";

    public string AiText => IsAiOn
        ? "AI programs you allowed can list your AI folders and sites and queue transfers; every change asks you first."
        : "AI programs on this PC can be allowed to list and move files through Ferry (MCP). Nothing is shared until you turn it on.";

    public string AiSettingsText => IsAiOn ? "AI settings" : "Turn on in Settings";

    /// <summary>The kill switch: off, every AI session ended, every AI transfer cancelled.</summary>
    [RelayCommand]
    private async Task StopAiHelpersAsync()
    {
        if (_main.Ai != null) await _main.Ai.StopAllAsync();
    }

    public ThisPcViewModel ThisPc { get; }
    public ObservableCollection<DeviceCardViewModel> Devices { get; } = [];
    public bool HasDevices => Devices.Count > 0;

    // ---- the map and who is alive ----

    private sealed class NoTicker : ITicker { public event Action Tick { add { } remove { } } }

    // A copy the background check can read while the Sites page changes its list on the UI thread.
    private volatile IReadOnlyList<Site> _saved = [];

    public MapViewModel Map { get; }
    /// <summary>Which devices answer. The page switches it on while it is shown.</summary>
    public DevicePresence DevicePresence { get; }

    /// <summary>The bottom row: devices that are alive now, then (when asked for) the rest.</summary>
    public ObservableCollection<DeviceCardViewModel> Shown { get; } = [];
    public IEnumerable<DeviceCardViewModel> Connected => Devices.Where(d => d.IsOnline);
    public IEnumerable<DeviceCardViewModel> NotConnected => Devices.Where(d => !d.IsOnline);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NotConnectedText))] public partial bool ShowNotConnected { get; set; } = true;
    public bool HasNotConnected => NotConnected.Any();
    public string NotConnectedText => $"{NotConnected.Count()} not connected {(ShowNotConnected ? "▾" : "▸")}";

    partial void OnShowNotConnectedChanged(bool value) => UpdateDevices();

    // ---- drop files on a device ----

    private readonly Func<Guid, IReadOnlyList<string>, CancellationToken, Task<SendResult>>? _send;
    private int _notice;

    public bool CanSend => _send != null && Edit?.IsEditing != true;
    /// <summary>Edit map; null without a place to keep it (tests).</summary>
    public MapEditViewModel? Edit { get; }
    /// <summary>One line about the last drop: connecting, or why it did not work.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNotice))] public partial string? Notice { get; set; }
    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    [RelayCommand]
    private void CloseNotice() => Notice = null;

    /// <summary>Sends files to a device; from there on its ferry on the map tells the story.</summary>
    public async Task SendAsync(DeviceCardViewModel card, IReadOnlyList<string> paths)
    {
        if (_send == null || paths.Count == 0) return;
        var mine = ++_notice;
        Notice = $"Sending to {card.Name}…";
        var result = await _send(card.Site.Id, paths, CancellationToken.None);
        // A failure is always shown; a success only clears its own line.
        if (result.Message != null) Notice = result.Message;
        else if (mine == _notice) Notice = null;
        UpdateAll();
    }

    [RelayCommand]
    private void ToggleNotConnected() => ShowNotConnected = !ShowNotConnected;

    private IReadOnlyList<Site> SavedSites() => [.. (_main.Sites?.Sites ?? []).Select(r => r.Site)];

    private bool InUse(Guid id) => _main.Browse?.Connection is { IsConnected: true } c && c.SiteId == id
        || _main.Browse?.Queue.LiveItems().Any(t => t.Site == id && t.State == Ferry.Core.Transfer.TransferState.Running) == true
        || _saved.FirstOrDefault(s => s.Id == id) is { } site && _main.Server?.LiveSessions.Any(s => MapViewModel.IsAt(site, s.Remote.Address)) == true;

    /// <summary>What Push knows about a PS5. "All sent" and "Off" say nothing about it being on now.</summary>
    private bool? PushSees(Guid id) => _main.Push?.For(id)?.Status switch
    {
        PushStatus.Pushing or PushStatus.LoginRefused or PushStatus.TargetProblem => true,
        PushStatus.Offline or PushStatus.NotAnswering => false,
        _ => null,
    };

    private void OnPresenceChanged()
    {
        if (_ui == null) UpdateAll();
        else _ui.Post(UpdateAll);
    }

    private Presence PresenceOf(Guid id)
    {
        var p = DevicePresence.Of(id);
        if (p == Presence.Connected) return p;
        if (_saved.FirstOrDefault(s => s.Id == id) is { } site && _tailscale?.IsOnline(site, false) == true)
            return Presence.Connected;
        return p;
    }

    private void UpdateAll()
    {
        UpdateDevices();
        Map.Refresh();
    }

    private int _discoveryTick;

    private void UpdateDevices()
    {
        if (DevicePresence.IsActive && ++_discoveryTick % 10 == 1)
        {
            _discovery?.Query();
            _tailscale?.RefreshInBackground();
        }
        var pictures = false;
        foreach (var card in Devices)
        {
            pictures |= ShowPicture(card);
            var tsOnline = _tailscale?.IsOnline(card.Site, card.IsPairedOnly) == true;
            if (card.IsPairedOnly)
            {
                var activeScreen = _main.Screen?.IsSharing == true
                    && string.Equals(_main.Screen.SessionDevice, card.Name, StringComparison.OrdinalIgnoreCase);
                var discovered = _discovery?.Hosts.Any(h => h.DeviceId == card.Site.DeviceId) == true;
                var activeFtp = _main.Server?.LiveSessions.Any(s => string.Equals(s.User, card.Name, StringComparison.OrdinalIgnoreCase)
                    || (card.Site.DeviceId is { } did && s.User?.EndsWith("-" + Ferry.Screen.Auth.DeviceId.Short(did), StringComparison.OrdinalIgnoreCase) == true)) == true;
                card.Presence = tsOnline || activeScreen || discovered || activeFtp ? Presence.Connected : Presence.Saved;
                card.Activity = DeviceActivity.None;
            }
            else
            {
                var p = DevicePresence.Of(card.Site.Id);
                card.Presence = tsOnline && p != Presence.Connected ? Presence.Connected : p;
                card.Activity = Map.ActivityOf(card.Site.Id);
            }
        }
        List<DeviceCardViewModel> shown = [.. Connected, .. ShowNotConnected ? NotConnected : []];
        if (!shown.SequenceEqual(Shown))
        {
            for (var i = Shown.Count - 1; i >= 0; i--) if (!shown.Contains(Shown[i])) Shown.RemoveAt(i);
            for (var i = 0; i < shown.Count; i++)
            {
                var at = Shown.IndexOf(shown[i]);
                if (at < 0) Shown.Insert(i, shown[i]);
                else if (at != i) Shown.Move(at, i);
            }
        }
        OnPropertyChanged(nameof(HasNotConnected));
        OnPropertyChanged(nameof(NotConnectedText));
        if (pictures) PicturesChanged?.Invoke();
    }

    /// <summary>Rebuilds the cards (sites changed, or an app was installed).</summary>
    public void Refresh()
    {
        _saved = SavedSites();
        Devices.Clear();
        foreach (var row in _main.Sites?.Sites ?? [])
        {
            LaunchApp? play;
            string? playPath;
            IReadOnlyList<PlayOptionViewModel> playOptions = [];
            if (row.Site.Kind == SiteKind.PC)
            {
                play = LaunchApp.Moonlight;
                playPath = _launcher.Find(LaunchApp.Moonlight);
            }
            else if (row.Site.Kind == SiteKind.PS5)
            {
                (play, playPath) = ResolvePs5Play();
                playOptions = Ps5Options(play ?? LaunchApp.PsRemotePlay);
            }
            else
            {
                play = null;
                playPath = null;
            }
            var rustDesk = row.Site.Kind == SiteKind.PC ? _launcher.Find(LaunchApp.RustDesk) : null;
            var (shipLabel, shipOptions) = ShipMenuFor(row.Site.Id, row.Site.Kind);
            var card = new DeviceCardViewModel(this, row.Site, row.CanViewScreen, play, playPath, rustDesk, playOptions,
                shipLabel: shipLabel, shipOptions: shipOptions);
            if (card.IsPs5)
            {
                var id = card.Site.Id;
                card.PushToggled = on => _main.Push?.SetEnabled(id, on);
                card.ShowPush(_main.Push?.For(id));
            }
            Devices.Add(card);
        }
        if (_paired != null)
        {
            var siteDeviceIds = (_main.Sites?.Sites ?? []).Select(r => r.Site.DeviceId).Where(id => id != null).ToHashSet();
            foreach (var p in _paired.Devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (siteDeviceIds.Contains(p.DeviceId)) continue;
                var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(p.DeviceId));
                var syntheticId = new Guid(hash.AsSpan(0, 16));
                var synthetic = new Site(syntheticId, p.Name,
                    new ConnectionProfile("", 2121, Protocol.FtpsExplicit, "", null), null, null, null)
                {
                    Kind = p.Kind,
                    DeviceId = p.DeviceId,
                };
                var (pShipLabel, pShipOptions) = ShipMenuFor(synthetic.Id, synthetic.Kind);
                Devices.Add(new DeviceCardViewModel(this, synthetic, canViewScreen: false, null, null, isPairedOnly: true,
                    shipLabel: pShipLabel, shipOptions: pShipOptions));
            }
        }
        OnPropertyChanged(nameof(HasDevices));
        UpdateAll();
    }

    /// <summary>What a PS5 card's Play starts: the saved choice when that app is installed, else the Auto order;
    /// nothing installed keeps the button visible but disabled (tooltip names the apps).</summary>
    private (LaunchApp? App, string? Path) ResolvePs5Play()
    {
        var wanted = _settings().Ps5PlayApp;
        if (wanted != Ps5Launcher.Auto)
        {
            var chosen = wanted switch
            {
                Ps5Launcher.ChiakiNg => LaunchApp.ChiakiNg,
                Ps5Launcher.OrbitPlay => LaunchApp.OrbitPlay,
                Ps5Launcher.PxPlay => LaunchApp.PxPlay,
                _ => LaunchApp.PsRemotePlay,
            };
            if (_launcher.Find(chosen) is { } chosenPath) return (chosen, chosenPath);
        }
        foreach (var app in Ps5AutoOrder)
            if (_launcher.Find(app) is { } path) return (app, path);
        return (LaunchApp.PsRemotePlay, null);
    }

    /// <summary>The launcher menu: only installed apps, and only when there is a choice (2 or more).</summary>
    private IReadOnlyList<PlayOptionViewModel> Ps5Options(LaunchApp current)
    {
        var installed = Ps5LauncherOrder.Where(a => _launcher.Find(a) != null).ToList();
        if (installed.Count < 2) return [];
        return [.. installed.Select(a => new PlayOptionViewModel(a, _launcher.Find(a)!, a == current, ChoosePs5Launcher))];
    }

    private (string Label, IReadOnlyList<ShipOptionViewModel> Options) ShipMenuFor(Guid deviceId, SiteKind kind)
    {
        var current = Map.ResolveShip(deviceId, kind);
        var options = _mapStore == null
            ? Array.Empty<ShipOptionViewModel>()
            : Map.Theme.Manifest.Ships
                .Select(s => new ShipOptionViewModel(s.Id, s.Label,
                    string.Equals(s.Id, current.Id, StringComparison.OrdinalIgnoreCase),
                    chosen => ChooseDeviceShip(deviceId, chosen)))
                .ToArray();
        return (current.Label, options);
    }

    public void ChooseDeviceShip(Guid deviceId, string shipId)
    {
        if (_mapStore == null) return;
        _mapStore.SetShip(deviceId, shipId);
        Refresh();
    }

    /// <summary>Picking from the menu: save the choice, rebuild the card (current marked); nothing is started.</summary>
    private void ChoosePs5Launcher(LaunchApp app)
    {
        var s = _settings();
        s.Ps5PlayApp = app switch
        {
            LaunchApp.ChiakiNg => Ps5Launcher.ChiakiNg,
            LaunchApp.OrbitPlay => Ps5Launcher.OrbitPlay,
            LaunchApp.PxPlay => Ps5Launcher.PxPlay,
            _ => Ps5Launcher.PsRemotePlay,
        };
        _save(s);
        Refresh();
    }

    private void OnPushChanged()
    {
        if (_ui == null) ShowPush();
        else _ui.Post(ShowPush);
    }

    private void ShowPush()
    {
        foreach (var card in Devices.Where(c => c.IsPs5)) card.ShowPush(_main.Push?.For(card.Site.Id));
    }

    private PushService? PushFor(DeviceCardViewModel? card) => card == null ? null : _main.Push?.For(card.Site.Id);

    /// <summary>Opens the PS5's staging folder in the file manager (a folder only, never a file).</summary>
    [RelayCommand]
    private void OpenStagingFolder(DeviceCardViewModel? card)
    {
        var folder = PushFor(card)?.Site.StagingFolder;
        if (folder != null && Directory.Exists(folder)) _launcher.Launch(folder);
    }

    [RelayCommand]
    private void RescanNow(DeviceCardViewModel? card) => PushFor(card)?.RescanNow();

    [RelayCommand]
    private void PushAnyway(HeldFileViewModel? held)
    {
        if (held != null) PushFor(held.Card)?.PushAnyway(held.Name);
    }

    private void OnConnectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionViewModel.IsConnected)) UpdateAll();
    }

    private SiteRowViewModel? Row(DeviceCardViewModel? card) =>
        card == null ? null : _main.Sites?.Sites.FirstOrDefault(r => r.Site.Id == card.Site.Id);

    [RelayCommand]
    private void Files(DeviceCardViewModel? card)
    {
        if (Row(card) is not { } row) return;
        _main.Go("browse");
        _main.Sites!.ConnectCommand.Execute(row);
    }

    [RelayCommand]
    private Task EditSiteAsync(DeviceCardViewModel? card) =>
        Row(card) is { } row ? _main.Sites!.EditCommand.ExecuteAsync(row) : Task.CompletedTask;

    [RelayCommand]
    private void ViewScreen(DeviceCardViewModel? card)
    {
        if (card is { CanViewScreen: true } && Row(card) is { } row) _main.Sites!.ViewScreenCommand.Execute(row);
    }

    [RelayCommand]
    private void Play(DeviceCardViewModel? card)
    {
        if (card?.PlayPath is { } path) _launcher.Launch(path);
    }

    [RelayCommand]
    private void LaunchRustDesk(DeviceCardViewModel? card)
    {
        if (card?.RustDeskPath is { } path) _launcher.Launch(path);
    }

    [RelayCommand]
    private void OpenScreenPage() => _main.Go("screen");

    [RelayCommand]
    private void OpenBrowse() => _main.Go("browse");

    [RelayCommand]
    private void OpenSettings() => _main.Go("settings");

    [RelayCommand]
    private async Task AddDeviceAsync()
    {
        if (_main.Sites is { OpenPairing: { } pair }) { pair(); return; }
        _main.Go("sites");
        if (_main.Sites != null) await _main.Sites.AddCommand.ExecuteAsync(null);
    }
}
