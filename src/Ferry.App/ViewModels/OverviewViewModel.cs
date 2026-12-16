using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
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
    internal DeviceCardViewModel(Site site, bool canViewScreen, LaunchApp? play, string? playPath, bool online)
    {
        Site = site;
        CanViewScreen = canViewScreen;
        PlayApp = play;
        PlayPath = playPath;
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
    public bool HasPlay => PlayApp != null;
    public bool CanPlay => PlayPath != null;
    public string PlayTooltip => (PlayApp, PlayPath) switch
    {
        (null, _) => "",
        (LaunchApp.Moonlight, null) => "Moonlight is not installed",
        (LaunchApp.Moonlight, _) => "Play with Moonlight",
        (_, null) => "chiaki-ng or PS Remote Play is not installed",
        (LaunchApp.ChiakiNg, _) => "Play with chiaki-ng",
        _ => "Play with PS Remote Play",
    };
}

/// <summary>The Overview page: this PC, saved devices, and where to go next. No invented online states.</summary>
public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly IAppLauncher _launcher;

    public OverviewViewModel(MainViewModel main, IAppLauncher launcher, MachineInfo machine)
    {
        _main = main;
        _launcher = launcher;
        ThisPc = new ThisPcViewModel(main, machine);
        if (main.Server != null) main.Server.PropertyChanged += (_, _) => ThisPc.Changed();
        if (main.Screen != null) main.Screen.PropertyChanged += (_, _) => ThisPc.Changed();
        if (main.Sites != null) main.Sites.Sites.CollectionChanged += (_, _) => Refresh();
        if (main.Browse != null) main.Browse.Connection.PropertyChanged += OnConnectionChanged;
        Refresh();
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
                SiteKind.PS5 => _launcher.Find(LaunchApp.ChiakiNg) != null ? LaunchApp.ChiakiNg : LaunchApp.PsRemotePlay,
                _ => (LaunchApp?)null,
            };
            Devices.Add(new DeviceCardViewModel(row.Site, row.CanViewScreen, play, play is { } app ? _launcher.Find(app) : null,
                IsConnectedTo(row.Site)));
        }
        OnPropertyChanged(nameof(HasDevices));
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
