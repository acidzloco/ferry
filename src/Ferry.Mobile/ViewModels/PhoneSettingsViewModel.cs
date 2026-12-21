using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.Mobile.Services;

namespace Ferry.Mobile.ViewModels;

public sealed record DownloadRootOption(string Path, string Name)
{
    public override string ToString() => Name;
}

/// <summary>The phone's Settings page: storage access, granted folders, default download folder, device name, Device check,
/// log sharing, version and licences.</summary>
public sealed partial class PhoneSettingsViewModel : ObservableObject
{
    private readonly MobileComposition _app;
    private readonly Func<byte[]> _clip;
    private bool _loading;

    public PhoneSettingsViewModel(MobileComposition app, Func<byte[]> clip)
    {
        _app = app;
        _clip = clip;
        app.PhoneStorage.Changed += () => app.Ui.Post(Refresh);
        Refresh();
    }

    public ObservableCollection<GrantedTree> Trees { get; } = [];
    public ObservableCollection<DownloadRootOption> DownloadRoots { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(AllFilesText))] public partial bool AllFilesGranted { get; private set; }
    public string AllFilesText => AllFilesGranted
        ? "On: Phone storage is listed under Files."
        : "Off: Ferry sees only the folders you add.";

    [ObservableProperty] public partial string DeviceName { get; set; } = "";
    [ObservableProperty] public partial DownloadRootOption? DownloadRoot { get; set; }
    [ObservableProperty] public partial bool TouchControl { get; set; }

    public string Version { get; } = "Ferry " + (typeof(PhoneSettingsViewModel).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?");

    public string Licences => "Ferry is MIT licensed. It uses Avalonia, FluentFTP, SSH.NET, Concentus, AndroidX, Skia and other open-source libraries; their licences are under Notices.";

    [RelayCommand]
    private void ShowNotices()
    {
        var text = Asset("THIRD_PARTY_NOTICES.md") + "\n\n" + Asset("SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt");
        _ = _app.Dialogs.ShowSheetAsync(new NoticesSheet(text));
    }

    private static string Asset(string name)
    {
        using var s = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Ferry.Mobile/Assets/Notices/" + name));
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private void Refresh()
    {
        _loading = true;
        try
        {
            AllFilesGranted = _app.Platform.Storage.AllFilesGranted;
            Trees.Clear();
            foreach (var t in _app.Platform.Storage.PersistedTrees()) Trees.Add(t);
            DownloadRoots.Clear();
            foreach (var r in _app.PhoneFiles().Roots) DownloadRoots.Add(new DownloadRootOption(r.Path, r.Name));
            DeviceName = _app.DeviceName;
            DownloadRoot = DownloadRoots.FirstOrDefault(o => o.Path == _app.Settings.DefaultDownloadRoot);
            TouchControl = _app.Settings.TouchControl;
        }
        finally
        {
            _loading = false;
        }
    }

    partial void OnDeviceNameChanged(string value)
    {
        if (_loading) return;
        var name = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        _app.UpdateSettings(s => s with { DeviceName = name });
    }

    partial void OnDownloadRootChanged(DownloadRootOption? value)
    {
        if (!_loading) _app.UpdateSettings(s => s with { DefaultDownloadRoot = value?.Path });
    }

    partial void OnTouchControlChanged(bool value)
    {
        if (!_loading) _app.UpdateSettings(s => s with { TouchControl = value });
    }

    [RelayCommand] private void RequestAllFiles() => _app.Platform.Storage.RequestAllFiles();

    [RelayCommand] private void Forget(GrantedTree? tree) { if (tree != null) _app.Platform.Storage.Forget(tree); }

    [RelayCommand] private Task AddFolderAsync() => _app.Platform.Storage.PickTreeAsync();

    [RelayCommand] private void ShareLog() => _app.Platform.ShareFile(Path.Combine(_app.Platform.Paths.Logs, "ferry.log"));

    [RelayCommand]
    private async Task DeviceCheckAsync()
    {
        var check = new DeviceCheckViewModel(_app, _app.Time, _clip());
        var shown = _app.Dialogs.ShowSheetAsync(check);
        await check.RunCommand.ExecuteAsync(null);
        await shown;
    }
}
