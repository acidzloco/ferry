using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Map;
using Ferry.App.Services;

namespace Ferry.App.ViewModels;

/// <summary>Edit map, the same on PC and phone: move ports, own picture, animation. Done keeps it, Cancel undoes all of it.</summary>
public sealed partial class MapEditViewModel : ObservableObject
{
    private readonly OverviewMapStore _store;
    internal OverviewMapStore Store => _store;
    private readonly MapViewModel _map;
    private readonly IDialogService? _dialogs;

    public MapEditViewModel(OverviewMapStore store, MapViewModel map, IDialogService? dialogs)
    {
        _store = store;
        _map = map;
        _dialogs = dialogs;
        store.Changed += () =>
        {
            _map.Refresh();
            OnPropertyChanged(nameof(Picture));
            OnPropertyChanged(nameof(IsOwnPicture));
            OnPropertyChanged(nameof(Animate));
            OnPropertyChanged(nameof(IsAnimated));
        };
    }

    [ObservableProperty] public partial bool IsEditing { get; private set; }
    /// <summary>A picture is being read.</summary>
    [ObservableProperty] public partial bool IsBusy { get; private set; }

    public Avalonia.Media.Imaging.Bitmap? Picture => _store.Picture;
    public bool IsOwnPicture => _store.UseOwnPicture;
    public bool Animate { get => _store.Animate; set => _store.Animate = value; }
    /// <summary>The owner wants animation and the system doesn't ask for less motion.</summary>
    public bool IsAnimated => _store.Animate && !ReducedMotion.IsOn;

    public string Hint => _map.IsPhone ? "Drag the ports where you like." : "Drag the ports, or Tab to one and use the arrow keys.";

    [RelayCommand]
    private void Edit() => IsEditing = true;

    [RelayCommand]
    private async Task DoneAsync()
    {
        IsEditing = false;
        if (!_store.Save() && _dialogs != null) await _dialogs.ShowErrorAsync("Edit map", "Ferry could not save the map. It stays like this until Ferry closes.");
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!IsEditing) return;
        _store.Reload();
        IsEditing = false;
    }

    /// <summary>Moves a port to a place on the map (map space).</summary>
    public void MovePort(Guid device, MapPoint at)
    {
        if (IsEditing) _store.MovePort(device, new MapPoint(at.X / MapLayout.Width, at.Y / MapLayout.Height));
    }

    [RelayCommand]
    private void ResetPorts() => _store.ResetPorts();

    [RelayCommand]
    private void UseMalaysia() => _store.UseMalaysia();

    [RelayCommand]
    private async Task PickPictureAsync()
    {
        if (_dialogs == null) return;
        string? problem;
        try
        {
            await using var picked = await _dialogs.PickPictureAsync("Picture for the map");
            if (picked == null) return;
            IsBusy = true;
            problem = await _store.SetPictureAsync(picked);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"Could not open that picture: {e.Message}";
        }
        finally
        {
            IsBusy = false;
        }
        if (problem != null) await _dialogs.ShowErrorAsync("Edit map", problem);
        else if (!IsEditing) _store.Reload(); // cancelled meanwhile
    }
}
