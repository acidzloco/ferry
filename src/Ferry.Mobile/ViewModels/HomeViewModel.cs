using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Discovery;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.Mobile.ViewModels;

/// <summary>One saved device on Home: a row that is also a drop target.</summary>
public sealed partial class HomeDeviceViewModel(SiteRowViewModel row) : ObservableObject
{
    public SiteRowViewModel Row { get; } = row;
    public string Name => Row.Name;
    public Geometry Glyph { get; } = DeviceCardViewModel.GlyphOf(row.Site.Kind);
    public bool IsPc => Row.Site.Kind == SiteKind.PC;
    public bool IsPs5 => Row.Site.Kind == SiteKind.PS5;
    public bool IsPhone => Row.Site.Kind == SiteKind.Phone;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(IsOnline))] public partial Presence Presence { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(HasProgress), nameof(Percent))]
    public partial DeviceActivity Activity { get; set; } = DeviceActivity.None;
    /// <summary>Its screen when it was last viewed (memory only).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPicture))] public partial Bitmap? Picture { get; set; }

    /// <summary>Files are held over it: letting go sends them here.</summary>
    [ObservableProperty] public partial bool IsDropTarget { get; set; }

    public bool HasPicture => Picture != null;
    public bool IsOnline => Presence == Presence.Connected;
    public string StatusText => DeviceCardViewModel.StatusOf(Activity, Presence);
    public bool HasProgress => Activity.Progress != null;
    public double Percent => (Activity.Progress ?? 0) * 100;
}

/// <summary>The phone's first page: the live map, the saved devices, and what else is on the network. Adding, editing and
/// opening a site stay in <see cref="Sites"/>.</summary>
public sealed partial class HomeViewModel : ObservableObject, IBackTarget
{
    private readonly LastScreens _screens;
    private readonly OverviewMapStore _mapStore;
    private readonly Func<IReadOnlyList<LiveTransfer>> _live;
    private readonly IUiDispatcher _ui;

    public HomeViewModel(string deviceName, SitesViewModel sites, FilesViewModel files, Func<IReadOnlyList<SessionInfo>> sessions,
        LanDiscovery discovery, LastScreens screens, OverviewMapStore mapStore, IDialogService dialogs, ITicker ticker, IUiDispatcher ui,
        TimeProvider time, Func<string, int, CancellationToken, Task<bool>>? probe = null)
    {
        Sites = sites;
        _screens = screens;
        _mapStore = mapStore;
        _ui = ui;
        _live = files.Queue.LiveItems;
        IReadOnlyList<Site> Saved() => [.. Sites.Sites.Select(r => r.Site)];
        bool InUse(Guid id) => files.Connection is { IsConnected: true } c && c.SiteId == id
            || _live().Any(t => t.Site == id && t.State == TransferState.Running)
            || Saved().FirstOrDefault(s => s.Id == id) is { } site && sessions().Any(s => MapViewModel.IsAt(site, s.Remote.Address));
        Presence = new DevicePresence(Saved, InUse, _ => null, () => discovery.Hosts, time, probe);
        Map = new MapViewModel(deviceName, true, Saved, _live, sessions, Presence.Of, ticker, mapStore);
        Edit = new MapEditViewModel(mapStore, Map, dialogs);
        Map.IsEditing = () => Edit.IsEditing;
        ticker.Tick += Update;
        Presence.Changed += Post;
        discovery.Changed += Post;
        screens.Changed += _ => Post();
        sites.Sites.CollectionChanged += (_, _) => Rebuild();
        Rebuild();
    }

    public MapViewModel Map { get; }
    public MapEditViewModel Edit { get; }
    public SitesViewModel Sites { get; }
    public DevicePresence Presence { get; }

    public ObservableCollection<HomeDeviceViewModel> Devices { get; } = [];
    public ObservableCollection<HomeDeviceViewModel> Connected { get; } = [];
    public ObservableCollection<HomeDeviceViewModel> NotConnected { get; } = [];
    public ObservableCollection<FoundHostViewModel> Found => Sites.Found;
    public bool HasConnected => Connected.Count > 0;
    public bool HasNotConnected => NotConnected.Count > 0;
    public bool HasNoSites => Devices.Count == 0;

    /// <summary>The map covers the whole screen.</summary>
    [ObservableProperty] public partial bool IsMapOpen { get; private set; }
    /// <summary>Someone can see Home (the shell sets it): only then devices are checked and the map moves.</summary>
    [ObservableProperty] public partial bool IsActive { get; set; }

    /// <summary>A list of devices to send to is open: they are checked, though Home itself is not in front.</summary>
    [ObservableProperty] public partial bool IsPicking { get; set; }

    partial void OnIsActiveChanged(bool value) => Watch();
    partial void OnIsPickingChanged(bool value) => Watch();

    private void Watch()
    {
        Presence.IsActive = IsActive || IsPicking;
        if (Presence.IsActive) Refresh();
    }

    /// <summary>Where files can go: the connected devices first.</summary>
    public IReadOnlyList<HomeDeviceViewModel> Targets() => [.. Connected, .. NotConnected];

    [RelayCommand]
    private void OpenMap() => IsMapOpen = true;

    [RelayCommand]
    private void CloseMap()
    {
        Edit.CancelCommand.Execute(null);
        IsMapOpen = false;
        _openedByTurn = false;
    }

    private bool _openedByTurn;

    /// <summary>Phone sideways: the map fills the screen. Upright again: back to Home, unless the map was opened with a tap
    /// or is being edited.</summary>
    public void OnTurned(bool wide)
    {
        if (wide && !IsMapOpen) (_openedByTurn, IsMapOpen) = (true, true);
        else if (!wide && _openedByTurn && !Edit.IsEditing) CloseMap();
    }

    /// <summary>Back: out of Edit map (nothing kept), then out of the full map.</summary>
    public bool GoBack()
    {
        if (!IsMapOpen) return false;
        if (Edit.IsEditing) Edit.CancelCommand.Execute(null);
        else CloseMap();
        return true;
    }

    public void ChooseDeviceShip(Guid deviceId, string shipId)
    {
        _mapStore.SetShip(deviceId, shipId);
        Refresh();
    }

    private void Post() => _ui.Post(Refresh);

    private void Refresh()
    {
        Map.Refresh();
        Update();
    }

    private void Rebuild()
    {
        var old = Devices.ToDictionary(d => d.Row);
        Devices.Clear();
        foreach (var row in Sites.Sites) Devices.Add(old.GetValueOrDefault(row) ?? new HomeDeviceViewModel(row));
        OnPropertyChanged(nameof(HasNoSites));
        Refresh();
    }

    private void Update()
    {
        foreach (var d in Devices)
        {
            d.Presence = Presence.Of(d.Row.Site.Id);
            d.Activity = Map.ActivityOf(d.Row.Site.Id);
            d.Picture = d.IsPs5 ? null : _screens.Get(d.Row.Site.Id)?.Picture;
        }
        Put(Connected, [.. Devices.Where(d => d.IsOnline)]);
        Put(NotConnected, [.. Devices.Where(d => !d.IsOnline)]);
        OnPropertyChanged(nameof(HasConnected));
        OnPropertyChanged(nameof(HasNotConnected));
    }

    /// <summary>Changes only what is different, so a row being touched stays.</summary>
    private static void Put(ObservableCollection<HomeDeviceViewModel> list, List<HomeDeviceViewModel> now)
    {
        for (var i = list.Count - 1; i >= 0; i--) if (!now.Contains(list[i])) list.RemoveAt(i);
        for (var i = 0; i < now.Count; i++)
        {
            var at = list.IndexOf(now[i]);
            if (at < 0) list.Insert(i, now[i]);
            else if (at != i) list.Move(at, i);
        }
    }
}
