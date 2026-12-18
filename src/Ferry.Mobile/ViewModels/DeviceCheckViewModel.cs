using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.Mobile.Services;

namespace Ferry.Mobile.ViewModels;

/// <summary>Settings → Device check: runs the six checks of the Android parts, one after another (a sheet).</summary>
public sealed partial class DeviceCheckViewModel(MobileComposition app, TimeProvider time, byte[] clip) : SheetViewModel<bool>("Device check", false)
{
    public TimeProvider Time { get; } = time;
    public ObservableCollection<CheckResult> Results { get; } = [];
    [ObservableProperty] public partial bool IsRunning { get; private set; }

    [RelayCommand]
    private async Task RunAsync()
    {
        if (IsRunning) return;
        IsRunning = true;
        Results.Clear();
        try
        {
            var p = app.Platform;
            Results.Add(await Task.Run(() => DeviceChecks.Signer(() => p.DeviceKey)));
            Results.Add(await Task.Run(() => DeviceChecks.Sealer(() => p.Secrets)));
            var fs = app.PhoneFiles();
            var folder = app.Settings.DefaultDownloadRoot ?? fs.Roots.FirstOrDefault()?.Path;
            Results.Add(folder == null
                ? new CheckResult("Storage", false, "Add a phone folder first (Files → ⋮ → Add folder…).")
                : await Task.Run(() => DeviceChecks.Storage(fs, folder)));
            Results.Add(await Task.Run(() => DeviceChecks.Decoder(p.Decoder, clip)));
            Results.Add(await DeviceChecks.Tone(p.Audio, Time));
            Results.Add(DeviceChecks.Permissions(p.DeclaredPermissions));
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand] private void Close() => Complete(true);
}
