using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Sites;
using Ferry.Themes;

namespace Ferry.App.ViewModels;

/// <summary>A device shown in Shipyard's device picker (this PC or a saved/paired device).</summary>
public sealed record ShipyardDevice(Guid Id, string Name, SiteKind Kind, bool IsThisPc = false);

/// <summary>One device chip in the Shipyard header.</summary>
public sealed partial class ShipyardDeviceViewModel : ObservableObject
{
    private readonly Action<Guid> _select;

    internal ShipyardDeviceViewModel(ShipyardDevice device, string currentShipLabel, bool isCustom, bool isSelected, Action<Guid> select)
    {
        Id = device.Id;
        Name = device.Name;
        Kind = device.Kind;
        IsThisPc = device.IsThisPc;
        _select = select;
        CurrentShipLabel = currentShipLabel;
        IsCustom = isCustom;
        IsSelected = isSelected;
    }

    public Guid Id { get; }
    public string Name { get; }
    public SiteKind Kind { get; }
    public bool IsThisPc { get; }
    public bool IsPc => Kind == SiteKind.PC;
    public bool IsPs5 => Kind == SiteKind.PS5;
    public bool IsPhone => Kind == SiteKind.Phone;
    public string DeviceKindKey => MapViewModel.DeviceKindOf(Kind);
    public string KindLabel => IsThisPc ? "This PC" : Kind switch
    {
        SiteKind.PC => "PC",
        SiteKind.PS5 => "PS5",
        SiteKind.Phone => "Phone",
        _ => "Device",
    };
    public Geometry Glyph => DeviceCardViewModel.GlyphOf(Kind);

    [ObservableProperty] public partial string CurrentShipLabel { get; set; }
    [ObservableProperty] public partial bool IsCustom { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => _select(Id);
}

/// <summary>One ship card in the Shipyard gallery.</summary>
public sealed partial class ShipyardShipViewModel : ObservableObject
{
    private readonly Action<string> _pick;

    internal ShipyardShipViewModel(LoadedFleetTheme theme, ShipDefinition definition, bool isInUse, bool isKindDefault, Action<string> pick)
    {
        Theme = theme;
        Definition = definition;
        _pick = pick;
        IsInUse = isInUse;
        IsKindDefault = isKindDefault;
    }

    public LoadedFleetTheme Theme { get; }
    public ShipDefinition Definition { get; }
    public string Id => Definition.Id;
    public string Label => Definition.Label;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(BadgeText), nameof(HasBadge), nameof(ShowDefaultBadge))]
    public partial bool IsInUse { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(BadgeText), nameof(HasBadge), nameof(ShowDefaultBadge))]
    public partial bool IsKindDefault { get; set; }

    public string BadgeText => IsInUse ? "In use" : IsKindDefault ? "Default" : "";
    public bool HasBadge => IsInUse || IsKindDefault;
    public bool ShowDefaultBadge => !IsInUse && IsKindDefault;

    [RelayCommand]
    private void Pick() => _pick(Id);
}

/// <summary>The Shipyard page: browse all ships in the active theme and assign one to this PC or any saved device.</summary>
public sealed partial class ShipyardViewModel : ObservableObject
{
    private readonly OverviewMapStore? _store;
    private readonly LoadedFleetTheme _theme;
    private readonly Func<IReadOnlyList<ShipyardDevice>> _devicesSource;
    private readonly Action? _onChanged;
    private Guid _selectedDeviceId = Guid.Empty;
    private bool _updating;

    public ShipyardViewModel(OverviewViewModel? overview)
        : this(
            overview?.Edit?.Store,
            overview?.Map.Theme ?? FleetThemeLoader.Default,
            () => DevicesOf(overview),
            overview == null ? null : overview.Refresh)
    {
        if (overview != null)
            overview.Devices.CollectionChanged += OnOverviewDevicesChanged;
    }

    public ShipyardViewModel(OverviewMapStore? store, LoadedFleetTheme theme,
        Func<IReadOnlyList<ShipyardDevice>> devices, Action? onChanged = null)
    {
        _store = store;
        _theme = theme ?? FleetThemeLoader.Default;
        _devicesSource = devices;
        _onChanged = onChanged;
        if (_store != null) _store.Changed += OnStoreChanged;

        foreach (var def in _theme.Manifest.Ships)
            Ships.Add(new ShipyardShipViewModel(_theme, def, isInUse: false, isKindDefault: false, PickShip));

        Refresh();
    }

    public LoadedFleetTheme Theme => _theme;
    public string ThemeName => _theme.Manifest.Name;
    public string ThemeSummary => $"{_theme.Manifest.Name} · {Ships.Count} {(Ships.Count == 1 ? "ship" : "ships")}";

    public ObservableCollection<ShipyardDeviceViewModel> Devices { get; } = [];
    public ObservableCollection<ShipyardShipViewModel> Ships { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedDeviceSummary), nameof(CanUseDefault), nameof(HasMissingOverride), nameof(DefaultHint))]
    public partial ShipyardDeviceViewModel? SelectedDevice { get; private set; }

    /// <summary>True when the selected device has a saved override (so "Default for this kind" can clear it).</summary>
    public bool CanUseDefault => _store != null && SelectedDevice != null && _store.ShipOf(SelectedDevice.Id) != null;

    /// <summary>True when the selected device's saved ship ID is not present in the active theme.</summary>
    public bool HasMissingOverride
    {
        get
        {
            if (SelectedDevice is not { } dev) return false;
            var saved = _store?.ShipOf(dev.Id);
            if (string.IsNullOrWhiteSpace(saved)) return false;
            return !_theme.Manifest.Ships.Any(s => string.Equals(s.Id, saved, StringComparison.OrdinalIgnoreCase));
        }
    }

    public string SelectedDeviceSummary
    {
        get
        {
            if (SelectedDevice is not { } dev) return "";
            var resolved = ResolveFor(dev.Id, dev.DeviceKindKey);
            var saved = _store?.ShipOf(dev.Id);
            if (string.IsNullOrWhiteSpace(saved))
                return $"{dev.Name} · {resolved.Label} (default for {dev.KindLabel})";
            if (HasMissingOverride)
                return $"{dev.Name} · {resolved.Label} (theme fallback)";
            return $"{dev.Name} · {resolved.Label}";
        }
    }

    public string DefaultHint
    {
        get
        {
            if (SelectedDevice is not { } dev) return "";
            var def = _theme.ResolveShip(null, dev.DeviceKindKey);
            return $"Theme default for {dev.KindLabel}: {def.Label}";
        }
    }

    /// <summary>Selects a device by ID (this PC is <see cref="Guid.Empty"/>).</summary>
    public void SelectDevice(Guid deviceId)
    {
        var match = Devices.FirstOrDefault(d => d.Id == deviceId) ?? Devices.FirstOrDefault();
        if (match == null) return;
        _selectedDeviceId = match.Id;
        SelectedDevice = match;
        SyncSelectionState();
    }

    /// <summary>Assigns <paramref name="shipId"/> to the currently selected device, saving immediately.</summary>
    public void PickShip(string shipId)
    {
        if (SelectedDevice is not { } dev || string.IsNullOrWhiteSpace(shipId)) return;
        if (_store == null) return;
        _selectedDeviceId = dev.Id;
        _updating = true;
        try
        {
            _store.SetShip(dev.Id, shipId);
            _onChanged?.Invoke();
        }
        finally
        {
            _updating = false;
        }
        Refresh();
    }

    /// <summary>Reverts the selected device to the active theme's default ship for its device kind.</summary>
    [RelayCommand]
    private void UseDefault()
    {
        if (SelectedDevice is not { } dev || _store == null) return;
        _selectedDeviceId = dev.Id;
        _updating = true;
        try
        {
            _store.SetShip(dev.Id, null);
            _onChanged?.Invoke();
        }
        finally
        {
            _updating = false;
        }
        Refresh();
    }

    /// <summary>Rebuilds the device list and updates active-ship badges from the store and active theme.</summary>
    public void Refresh()
    {
        var list = _devicesSource();
        Devices.Clear();
        foreach (var d in list)
        {
            var kindKey = MapViewModel.DeviceKindOf(d.Kind);
            var resolved = ResolveFor(d.Id, kindKey);
            var saved = _store?.ShipOf(d.Id);
            var isCustom = !string.IsNullOrWhiteSpace(saved)
                && _theme.Manifest.Ships.Any(s => string.Equals(s.Id, saved, StringComparison.OrdinalIgnoreCase));
            Devices.Add(new ShipyardDeviceViewModel(d, resolved.Label, isCustom, d.Id == _selectedDeviceId, SelectDevice));
        }

        SelectedDevice = Devices.FirstOrDefault(d => d.Id == _selectedDeviceId) ?? Devices.FirstOrDefault();
        SyncSelectionState();
    }

    private ShipDefinition ResolveFor(Guid deviceId, string deviceKindKey) =>
        _theme.ResolveShip(_store?.ShipOf(deviceId), deviceKindKey);

    private void SyncSelectionState()
    {
        var selected = SelectedDevice;
        foreach (var d in Devices)
            d.IsSelected = selected != null && d.Id == selected.Id;

        if (selected != null)
        {
            var active = ResolveFor(selected.Id, selected.DeviceKindKey);
            var kindDefault = _theme.ResolveShip(null, selected.DeviceKindKey);
            foreach (var ship in Ships)
            {
                ship.IsInUse = string.Equals(ship.Id, active.Id, StringComparison.OrdinalIgnoreCase);
                ship.IsKindDefault = string.Equals(ship.Id, kindDefault.Id, StringComparison.OrdinalIgnoreCase);
            }
        }
        else
        {
            foreach (var ship in Ships)
            {
                ship.IsInUse = false;
                ship.IsKindDefault = false;
            }
        }

        OnPropertyChanged(nameof(SelectedDeviceSummary));
        OnPropertyChanged(nameof(CanUseDefault));
        OnPropertyChanged(nameof(HasMissingOverride));
        OnPropertyChanged(nameof(DefaultHint));
    }

    private void OnStoreChanged()
    {
        if (!_updating) Refresh();
    }

    private void OnOverviewDevicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_updating) Refresh();
    }

    private static IReadOnlyList<ShipyardDevice> DevicesOf(OverviewViewModel? overview)
    {
        if (overview == null)
            return [new ShipyardDevice(Guid.Empty, "This PC", SiteKind.PC, IsThisPc: true)];

        var list = new List<ShipyardDevice>(1 + overview.Devices.Count)
        {
            new(Guid.Empty, overview.ThisPc.Name, SiteKind.PC, IsThisPc: true),
        };
        foreach (var card in overview.Devices)
            list.Add(new ShipyardDevice(card.Site.Id, card.Name, card.Kind, IsThisPc: false));
        return list;
    }
}
