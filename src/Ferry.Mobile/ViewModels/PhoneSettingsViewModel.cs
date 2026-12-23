using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.Core.Server;
using Ferry.Core.Storage;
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
        Paired = new Ferry.App.ViewModels.PairedDevicesViewModel(app.Pairing, app.Dialogs, app.Ui);
        app.PhoneStorage.Changed += () => app.Ui.Post(Refresh);
        app.Host.Changed += () => app.Ui.Post(RefreshHost);
        app.ScreenHost.Changed += () => app.Ui.Post(RefreshScreenHost);
        Refresh();
    }

    /// <summary>Who may use this phone, and Remove.</summary>
    public Ferry.App.ViewModels.PairedDevicesViewModel Paired { get; }
    /// <summary>Folder grants and "Share from this phone" (not on iOS).</summary>
    public bool HasFolderGrants => _app.Platform.HasFolderGrants;
    public ObservableCollection<GrantedTree> Trees { get; } = [];
    public ObservableCollection<DownloadRootOption> DownloadRoots { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(AllFilesText))] public partial bool AllFilesGranted { get; private set; }
    public string AllFilesText => AllFilesGranted
        ? "On: Phone storage is listed under Files."
        : "Off: Ferry sees only the folders you add.";

    [ObservableProperty] public partial string DeviceName { get; set; } = "";
    [ObservableProperty] public partial DownloadRootOption? DownloadRoot { get; set; }
    [ObservableProperty] public partial bool TouchControl { get; set; }

    // ---- Share from this phone (FTP over one picked folder) ----
    private GrantedTree? _hostTree;

    [ObservableProperty] public partial string HostTreeText { get; private set; } = "No folder chosen.";
    [ObservableProperty] public partial string HostUser { get; set; } = "ferry";
    [ObservableProperty] public partial string HostPassword { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HostButtonText))] public partial bool HostRunning { get; private set; }
    [ObservableProperty] public partial string HostStatus { get; private set; } = "";
    public string HostButtonText => HostRunning ? "Stop sharing" : "Start sharing";

    // ---- Share this phone's screen (Phase 1+2+3: view, sound, optional Accessibility control) ----
    private bool _syncingControl;
    [ObservableProperty] public partial bool ScreenAvailable { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScreenButtonText)), NotifyPropertyChangedFor(nameof(ShowEnableControlHint))]
    public partial bool ScreenSharing { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEnableControlHint))] public partial bool ScreenControlAvailable { get; private set; }
    [ObservableProperty] public partial bool CanAllowScreenControl { get; private set; }
    [ObservableProperty] public partial bool AllowScreenControl { get; set; }
    [ObservableProperty] public partial string ScreenStatus { get; private set; } = "";
    public string ScreenButtonText => ScreenSharing ? "Stop sharing screen" : "Start sharing screen";
    public bool ShowEnableControlHint => ScreenSharing && !ScreenControlAvailable;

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
            _hostTree = _app.Settings.HostTreeKey is { } hostKey ? Trees.FirstOrDefault(t => t.Key == hostKey) : null;
            HostTreeText = _hostTree is null
                ? "No folder chosen. Pick one folder just for sharing (not the whole storage)."
                : $"Folder: {_hostTree.Name}";
            HostUser = _app.Settings.HostUser ?? HostUser;
            HostPassword = _app.Platform.Secrets.Get(PhoneHost.PasswordSecretKey) ?? "";
            RefreshHost();
            ScreenAvailable = _app.Platform.CanShareScreen;
            RefreshScreenHost();
        }
        finally
        {
            _loading = false;
        }
    }

    [RelayCommand]
    private async Task ToggleScreenAsync()
    {
        try
        {
            if (_app.ScreenHost.IsRunning)
            {
                await _app.ScreenHost.StopAsync();
            }
            else
            {
                EnsureScreenAccount();
                await _app.ScreenHost.StartAsync();
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _app.Log.Error("screen host: toggle failed", e);
            ScreenStatus = "Screen sharing failed: " + e.Message;
            return;
        }
        RefreshScreenHost();
    }

    /// <summary>
    /// Screen viewers sign in with the phone-host account. When there is none yet, make it here from the user +
    /// password typed in the "Share from this phone" card above — screen sharing needs no FTP folder, only the account
    /// (a password of at least 6 characters; otherwise the Start gives its "make the account" text).
    /// </summary>
    private void EnsureScreenAccount()
    {
        try
        {
            var store = _app.Users;
            if (store.Users.Any(u => u.DeviceId == null)) return;
            if (HostPassword.Length < 6) return;
            var user = string.IsNullOrWhiteSpace(HostUser) ? "ferry" : HostUser.Trim();
            HostUser = user;
            store.AddOrUpdate(user, HostPassword, PhonePaths.SafScheme + "k1", readOnly: false);
        }
        catch (ArgumentException)
        {
            // left to StartAsync: it shows the "make the share account" message
        }
    }

    private void RefreshScreenHost()
    {
        ScreenSharing = _app.ScreenHost.IsRunning;
        ScreenControlAvailable = _app.Platform.CanControlScreen;
        CanAllowScreenControl = _app.ScreenHost.CanAllowControl;
        var activeControl = _app.ScreenHost.ControlActive;
        if (AllowScreenControl != activeControl) SyncAllowControl(activeControl);
        if (ScreenSharing)
        {
            var (_, lan) = Ferry.App.Services.MachineInfo.CurrentAddresses();
            var viewer = _app.ScreenHost.Viewer is { } v
                ? (activeControl ? $"{v} is viewing and controlling your screen." : $"{v} is viewing your screen.")
                : "Waiting for a PC to connect.";
            ScreenStatus = $"Sharing this phone's screen on {lan ?? "Wi-Fi"}:{_app.ScreenHost.Port} — {viewer} A PC running Ferry lists this phone under \"Found on your network\" (View screen).";
        }
        else
        {
            ScreenStatus = _app.ScreenHost.Error ?? "";
        }
    }

    partial void OnAllowScreenControlChanged(bool value)
    {
        if (_syncingControl) return;
        var ok = _app.ScreenHost.SetControl(value);
        if (value && !ok) SyncAllowControl(false);
    }

    private void SyncAllowControl(bool value)
    {
        _syncingControl = true;
        try { AllowScreenControl = value; }
        finally { _syncingControl = false; }
    }

    [RelayCommand] private void OpenAccessibilitySettings() => _app.Platform.RequestScreenControlSettings();

    partial void OnHostUserChanged(string value)
    {
        if (!_loading) _app.UpdateSettings(s => s with { HostUser = string.IsNullOrWhiteSpace(value) ? null : value.Trim() });
    }

    partial void OnHostPasswordChanged(string value)
    {
        if (_loading) return;
        try
        {
            if (string.IsNullOrEmpty(value)) _app.Platform.Secrets.Remove(PhoneHost.PasswordSecretKey);
            else _app.Platform.Secrets.Set(PhoneHost.PasswordSecretKey, value);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or NotSupportedException)
        {
            HostStatus = "The password could not be saved in the phone's secret store.";
        }
    }

    /// <summary>The system folder picker: one folder is granted, and only that folder is ever served.</summary>
    [RelayCommand]
    private async Task PickHostFolderAsync()
    {
        var picked = await _app.Platform.Storage.PickTreeAsync();
        if (picked == null) return;
        if (PhoneHost.TreeProblem(picked) is { } why)
        {
            HostStatus = why;
            return;
        }
        _app.UpdateSettings(s => s with { HostTreeKey = picked.Key });
        Refresh();
        HostStatus = "";
    }

    [RelayCommand]
    private void NewHostPassword() => HostPassword = PhoneHost.NewPassword();

    [RelayCommand]
    private async Task ToggleHostAsync()
    {
        if (_app.Host.IsRunning)
        {
            await _app.Host.StopAsync();
            RefreshHost();
            return;
        }
        if (_hostTree is null)
        {
            HostStatus = "Pick a folder to share first.";
            return;
        }
        if (string.IsNullOrEmpty(HostPassword)) HostPassword = PhoneHost.NewPassword();
        var user = string.IsNullOrWhiteSpace(HostUser) ? "ferry" : HostUser.Trim();
        HostUser = user;
        await _app.Host.StartAsync(_hostTree, user, HostPassword);
        RefreshHost();
    }

    private void RefreshHost()
    {
        HostRunning = _app.Host.IsRunning;
        if (HostRunning)
        {
            var (_, lan) = Ferry.App.Services.MachineInfo.CurrentAddresses();
            HostStatus = $"ftp://{lan ?? "this phone"}:{_app.Host.Port}/  ·  user {_app.Host.UserName}. " +
                         "A PC running Ferry lists this phone under \"Found on your network\". Keep Ferry open — the notification keeps it awake.";
        }
        else
        {
            HostStatus = _app.Host.Error ?? "";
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
