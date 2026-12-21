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
    internal DeviceCardViewModel(Site site, bool canViewScreen, LaunchApp? play, string? playPath, bool online, string? rustDeskPath = null)
    {
        Site = site;
        CanViewScreen = canViewScreen;
        PlayApp = play;
        PlayPath = playPath;
        RustDeskPath = rustDeskPath;
        IsOnline = online;
    }

    public Site Site { get; }
    public string Name => Site.Name;
    public SiteKind Kind => Site.Kind;
    public string Subtitle => Site.ProfileWithoutSecret.Protocol switch
    {
        Protocol.Ftp => "FTP",
        Protocol.FtpsExplicit => "FTPS",
        Protocol.FtpsImplicit => "FTPS (implicit)",
        _ => "SFTP",
    };
    public string Address => $"{Site.ProfileWithoutSecret.Host}:{Site.ProfileWithoutSecret.Port}";
    public bool CanViewScreen { get; }

    public bool IsPc => Kind == SiteKind.PC;
    public bool IsPs5 => Kind == SiteKind.PS5;
    public bool IsPhone => Kind == SiteKind.Phone;

    /// <summary>A small outline drawing of the device kind (Ferry's own, 24x24 units).</summary>
    public Avalonia.Media.Geometry Glyph => Avalonia.Media.Geometry.Parse(Kind switch
    {
        SiteKind.PC => "M3,4 H21 V16 H3 Z M9,20 H15 M12,16 V20",
        SiteKind.PS5 => "M7,8 H17 A4,4 0 0 1 21,12 V14 A3,3 0 0 1 15.5,15.6 L14.5,14 H9.5 L8.5,15.6 A3,3 0 0 1 3,14 V12 A4,4 0 0 1 7,8 Z M7,11 V13 M6,12 H8",
        SiteKind.Phone => "M8,2 H16 A2,2 0 0 1 18,4 V20 A2,2 0 0 1 16,22 H8 A2,2 0 0 1 6,20 V4 A2,2 0 0 1 8,2 Z M11,18 H13",
        _ => "M4,5 H20 V19 H4 Z M4,9 H20",
    });

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText))] public partial bool IsOnline { get; set; }
    public string StatusText => IsOnline ? "Connected" : "Saved · not connected";

    internal LaunchApp? PlayApp { get; }
    internal string? PlayPath { get; }
    internal string? RustDeskPath { get; }
    public bool HasRustDesk => RustDeskPath != null;
    public bool HasPlay => PlayApp != null;
    public bool CanPlay => PlayPath != null;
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
        (_, null) => "chiaki-ng, PXPlay or PS Remote Play is not installed",
        (LaunchApp.ChiakiNg, _) => "Play with chiaki-ng",
        (LaunchApp.PxPlay, _) => "Play with PXPlay",
        _ => "Play with PS Remote Play",
    };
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

    public OverviewViewModel(MainViewModel main, IAppLauncher launcher, MachineInfo machine, IUiDispatcher? ui = null)
    {
        _main = main;
        _launcher = launcher;
        _ui = ui;
        if (main.Push != null) main.Push.Changed += OnPushChanged; // any thread
        ThisPc = new ThisPcViewModel(main, machine);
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

    /// <summary>Rebuilds the cards (sites changed, or an app was installed).</summary>
    public void Refresh()
    {
        Devices.Clear();
        foreach (var row in _main.Sites?.Sites ?? [])
        {
            var play = row.Site.Kind switch
            {
                SiteKind.PC => LaunchApp.Moonlight,
                SiteKind.PS5 => _launcher.Find(LaunchApp.ChiakiNg) != null ? LaunchApp.ChiakiNg
                    : _launcher.Find(LaunchApp.PxPlay) != null ? LaunchApp.PxPlay
                    : LaunchApp.PsRemotePlay,
                _ => (LaunchApp?)null,
            };
            var rustDesk = row.Site.Kind == SiteKind.PC ? _launcher.Find(LaunchApp.RustDesk) : null;
            var card = new DeviceCardViewModel(row.Site, row.CanViewScreen, play, play is { } app ? _launcher.Find(app) : null,
                IsConnectedTo(row.Site), rustDesk);
            if (card.IsPs5)
            {
                var id = card.Site.Id;
                card.PushToggled = on => _main.Push?.SetEnabled(id, on);
                card.ShowPush(_main.Push?.For(id));
            }
            Devices.Add(card);
        }
        OnPropertyChanged(nameof(HasDevices));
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

    private bool IsConnectedTo(Site site) =>
        _main.Browse?.Connection is { IsConnected: true } c && c.SiteId == site.Id;

    private void OnConnectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ConnectionViewModel.IsConnected)) return;
        foreach (var card in Devices) card.IsOnline = IsConnectedTo(card.Site);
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
        _main.Go("sites");
        if (_main.Sites != null) await _main.Sites.AddCommand.ExecuteAsync(null);
    }
}
