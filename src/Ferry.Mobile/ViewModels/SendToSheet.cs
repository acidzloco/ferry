using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;

namespace Ferry.Mobile.ViewModels;

/// <summary>Share → Ferry: which device gets the files. True once they are on their way (Queue shows them).</summary>
public sealed partial class SendToSheet(IReadOnlyList<string> names, IReadOnlyList<HomeDeviceViewModel> devices,
    Func<Guid, CancellationToken, Task<SendResult>> send) : SheetViewModel<bool>("Send to", false)
{
    public const string NoDevicesText = "Add a device first: Home → Scan to pair a PC. Then share again.";
    private readonly CancellationTokenSource _cancel = new();

    public string FilesText { get; } = names.Count == 1 ? names[0] : $"{names.Count} files";
    public IReadOnlyList<HomeDeviceViewModel> Devices { get; } = devices;
    public bool HasNoDevices => Devices.Count == 0;

    /// <summary>What is happening, or why it did not work; null at first.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string? Message { get; private set; }
    public bool HasMessage => Message != null;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PickCommand))] public partial bool IsBusy { get; private set; }

    private bool CanPick => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanPick))]
    private async Task PickAsync(HomeDeviceViewModel device)
    {
        IsBusy = true;
        Message = $"Connecting to {device.Name}…";
        var result = await send(device.Row.Site.Id, _cancel.Token);
        IsBusy = false;
        Message = result.Message;
        if (result.Ok) Complete(true);
    }

    public override void Cancel()
    {
        _cancel.Cancel();
        base.Cancel();
    }
}
