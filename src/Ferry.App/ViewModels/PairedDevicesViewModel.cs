using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;

namespace Ferry.App.ViewModels;

public sealed record PairedDeviceRow(string DeviceId, string Name, string Detail);

/// <summary>Settings → Paired devices, on the PC and the phone: who may use this device, and Remove.</summary>
public sealed partial class PairedDevicesViewModel : ObservableObject
{
    private readonly PairingContext _pairing;
    private readonly IDialogService _dialogs;

    public PairedDevicesViewModel(PairingContext pairing, IDialogService dialogs, IUiDispatcher ui)
    {
        _pairing = pairing;
        _dialogs = dialogs;
        pairing.Paired.Changed += () => ui.Post(Reload);
        pairing.Users.AccountChanged += _ => ui.Post(Reload);
        pairing.Allowed.Changed += () => ui.Post(Reload);
        Reload();
    }

    public ObservableCollection<PairedDeviceRow> Devices { get; } = [];
    public bool HasDevices => Devices.Count > 0;

    private void Reload()
    {
        Devices.Clear();
        foreach (var d in _pairing.Paired.Devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var may = (_pairing.Paired.HasFiles(d.DeviceId), _pairing.Paired.HasScreen(d.DeviceId)) switch
            {
                (true, true) => "Files and screen",
                (true, false) => "Files",
                (false, true) => "Screen",
                _ => "No access",
            };
            Devices.Add(new PairedDeviceRow(d.DeviceId, d.Name, $"{may} · paired {d.PairedUtc.ToLocalTime():d MMM yyyy}"));
        }
        OnPropertyChanged(nameof(HasDevices));
    }

    [RelayCommand]
    private async Task RenameAsync(PairedDeviceRow? row)
    {
        if (row == null) return;
        var next = await _dialogs.PromptAsync("Rename device", row.Name);
        if (!string.IsNullOrWhiteSpace(next) && next.Trim() != row.Name)
            await Task.Run(() => _pairing.Paired.Rename(row.DeviceId, next.Trim()));
    }

    [RelayCommand]
    private async Task RemoveAsync(PairedDeviceRow? row)
    {
        if (row == null || !await _dialogs.ConfirmAsync("Remove device",
                $"Remove \"{row.Name}\"? It is disconnected now and can no longer use this device. To use it again, pair again.")) return;
        await Task.Run(() => _pairing.Paired.Remove(row.DeviceId));
    }
}
