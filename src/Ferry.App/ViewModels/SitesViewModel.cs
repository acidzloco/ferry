using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Discovery;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.ViewModels;

/// <summary>A Ferry host found on the LAN by mDNS (a hint for the site editor, never a saved site by itself).</summary>
public sealed class FoundHostViewModel(DiscoveredHost host)
{
    public DiscoveredHost Host { get; } = host;
    public string Name => Host.Name;
    public string Address => Host.FtpPort > 0 ? $"{Host.Addresses[0]}:{Host.FtpPort}"
        : Host.ScreenPort > 0 ? $"{Host.Addresses[0]} · screen only" : Host.Addresses[0].ToString();
    public string Detail => Host.HostName;
}

public sealed class SiteRowViewModel(Site site, bool screenViewer = false, LaunchApp? playApp = null,
    string? playPath = null, string? rustDeskPath = null)
{
    public Site Site { get; } = site;

    /// <summary>View screen is offered: this device can show a remote screen and the site's kind can host one.</summary>
    public bool CanViewScreen { get; } = screenViewer && SiteKinds.HasScreen(site.Kind);
    public string? PlayPath { get; } = playPath;
    public bool HasPlay => PlayPath != null;
    public string PlayLabel => playApp switch
    {
        LaunchApp.Moonlight => "Moonlight",
        LaunchApp.ChiakiNg => "chiaki-ng",
        LaunchApp.PxPlay => "PXPlay",
        LaunchApp.OrbitPlay => "Orbit Play",
        LaunchApp.PsRemotePlay => "PS Remote Play",
        _ => "Play",
    };
    public string? RustDeskPath { get; } = rustDeskPath;
    public bool HasRustDesk => RustDeskPath != null;
    public string Name => Site.Name;
    public string Folder => Site.Folder ?? "";
    public string Address
    {
        get
        {
            var p = Site.ProfileWithoutSecret;
            var scheme = p.Protocol switch
            {
                Protocol.FtpsExplicit => "ftpes",
                Protocol.FtpsImplicit => "ftps",
                Protocol.Sftp => "sftp",
                _ => "ftp",
            };
            return $"{scheme}://{p.Host}:{p.Port}";
        }
    }
}

/// <summary>The Sites page: saved connections, grouped by folder.</summary>
public sealed partial class SitesViewModel : ObservableObject
{
    private readonly SiteStore _store;
    private readonly IDialogService _dialogs;
    private readonly Action<ScreenViewerTarget, Action<string>, Action<bool>, Action<int>>? _viewScreen;
    private readonly Func<Guid, Task>? _dropAiSite;
    private readonly bool _pushAvailable;
    private readonly IAppLauncher _launcher;
    private readonly LanDiscovery? _discovery;
    private readonly IUiDispatcher? _ui;

    /// <param name="viewScreen">Opens a remote-screen viewer (target, save-the-pin, save-the-mute); null where viewing isn't available.</param>
    /// <param name="dropAiSite">An AI site was unticked, moved to another folder or deleted: close its AI connection and
    /// cancel its queued AI transfers.</param>
    /// <param name="pushAvailable">False on the phone: the editor hides Push / staging / AI and saving leaves them as they are.</param>
    /// <param name="discovery">LAN discovery: other Ferry hosts appear under "Found on your network" as hints for the
    /// site editor; nothing is saved until the owner adds it.</param>
    public SitesViewModel(SiteStore store, IDialogService dialogs, Action<ScreenViewerTarget, Action<string>, Action<bool>, Action<int>>? viewScreen = null,
        Func<Guid, Task>? dropAiSite = null, bool pushAvailable = true, IAppLauncher? launcher = null,
        LanDiscovery? discovery = null, IUiDispatcher? ui = null)
    {
        _pushAvailable = pushAvailable;
        _store = store;
        _dialogs = dialogs;
        _viewScreen = viewScreen;
        _dropAiSite = dropAiSite;
        _launcher = launcher ?? NoAppLauncher.Instance;
        _discovery = discovery;
        _ui = ui;
        Reload();
        if (_discovery != null)
        {
            _discovery.Changed += OnDiscoveryChanged;
            RefreshFound();
        }
    }

    public ObservableCollection<SiteRowViewModel> Sites { get; } = [];

    /// <summary>Hosts found on the LAN (mDNS), shown above the saved sites.</summary>
    public ObservableCollection<FoundHostViewModel> Found { get; } = [];

    public bool HasFound => Found.Count > 0;

    private void OnDiscoveryChanged()
    {
        if (_ui != null) _ui.Post(RefreshFound);
        else RefreshFound();
    }

    /// <summary>Rebuilds the "found" list from the browser's snapshot (UI thread).</summary>
    public void RefreshFound()
    {
        var hosts = _discovery?.Hosts ?? [];
        // A paired device found at another home address: remember it, so it is reached there first.
        foreach (var h in hosts)
            if (h.DeviceId.Length > 0 && h.Addresses.Count > 0 && !h.Addresses.Any(a => _store.Sites.Any(s => s.DeviceId == h.DeviceId && s.Hosts.Contains(a.ToString()))))
                _store.SeenAt(h.DeviceId, h.Addresses[0].ToString());
        Found.Clear();
        foreach (var h in hosts)
            if (h.FtpPort > 0 || h.ScreenPort > 0) Found.Add(new FoundHostViewModel(h));
        OnPropertyChanged(nameof(HasFound));
    }

    /// <summary>Opens the site editor pre-filled from a found host; a site is saved only when the owner confirms.</summary>
    [RelayCommand]
    private Task AddFoundAsync(FoundHostViewModel? row)
    {
        if (row == null) return Task.CompletedTask;
        var h = row.Host;
        var e = SiteEditorViewModel.New();
        e.Name = h.Name;
        e.Host = h.Addresses[0].ToString();
        if (h.FtpPort > 0) e.Port = h.FtpPort;
        if (h.ScreenPort > 0)
        {
            e.ScreenPort = h.ScreenPort;
            if (h.FtpPort == 0) e.Kind = SiteKind.Other; // a phone that only shares its screen: viewable like a PC
        }
        return CreateAsync(Editor(e));
    }

    public event Action<Site>? ConnectRequested;

    public void Reload()
    {
        Sites.Clear();
        foreach (var s in _store.Sites.OrderBy(s => s.Folder ?? "", StringComparer.OrdinalIgnoreCase)
                     .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var (playApp, playPath) = FindPlayApp(s.Kind);
            var rustDesk = s.Kind == SiteKind.PC ? _launcher.Find(LaunchApp.RustDesk) : null;
            Sites.Add(new SiteRowViewModel(s, _viewScreen != null, playApp, playPath, rustDesk));
        }
    }

    private (LaunchApp?, string?) FindPlayApp(SiteKind kind)
    {
        LaunchApp[] candidates = kind switch
        {
            SiteKind.PC => [LaunchApp.Moonlight],
            SiteKind.PS5 => [LaunchApp.ChiakiNg, LaunchApp.OrbitPlay, LaunchApp.PxPlay, LaunchApp.PsRemotePlay],
            _ => [],
        };
        foreach (var app in candidates)
            if (_launcher.Find(app) is { } path) return (app, path);
        return (null, null);
    }

    [RelayCommand]
    private void LaunchPlay(SiteRowViewModel row)
    {
        if (row.PlayPath is { } path) _launcher.Launch(path);
    }

    [RelayCommand]
    private void LaunchRustDesk(SiteRowViewModel row)
    {
        if (row.RustDeskPath is { } path) _launcher.Launch(path);
    }

    /// <summary>Opens "Add device"; null where this device has no such panel.</summary>
    public Action? OpenPairing { get; set; }
    public bool CanPair => OpenPairing != null;

    [RelayCommand]
    private void Pair() => OpenPairing?.Invoke();

    /// <summary>"Check": one real connection to its files and its screen, and the likely cause when one fails.</summary>
    [RelayCommand]
    private async Task CheckAsync(SiteRowViewModel? row)
    {
        if (row == null || Current(row) is not { } site) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        string result;
        try { result = ReachCheck.Describe(site.Name, await Task.Run(() => ReachCheck.DeviceAsync(site, _store.Resolve(site), limit.Token))); }
        catch (OperationCanceledException) { result = $"{site.Name} did not answer in time."; }
        await _dialogs.ShowErrorAsync("Connection check", result);
    }

    [RelayCommand]
    private Task AddAsync() => CreateAsync(Editor(SiteEditorViewModel.New()));

    [RelayCommand]
    private Task AddPs5Async() => CreateAsync(Editor(SiteEditorViewModel.Ps5()));

    private SiteEditorViewModel Editor(SiteEditorViewModel editor)
    {
        editor.PushAvailable = _pushAvailable;
        return editor;
    }

    private async Task CreateAsync(SiteEditorViewModel editor)
    {
        if (!await _dialogs.EditSiteAsync(editor) || !editor.IsValid) return;
        if (editor.EnsureStagingFolder() is { } error) { await _dialogs.ShowErrorAsync("Site", error); return; }
        var site = _store.Save(editor.Name.Trim(), editor.ToProfile(null), NullIfEmpty(editor.Folder), screenPort: editor.ScreenPort, kind: editor.Kind);
        SaveFolders(site.Id, editor);
        if (editor.PushAvailable) _store.UpdateAi(site.Id, editor.AiEnabled, NullIfEmpty(editor.AiRemoteFolder.Trim()));
        Reload();
    }

    /// <summary>The site as stored now: a pin or last folders may have been saved since the list was loaded.</summary>
    private Site? Current(SiteRowViewModel row) => _store.Sites.FirstOrDefault(s => s.Id == row.Site.Id);

    [RelayCommand]
    private async Task EditAsync(SiteRowViewModel? row)
    {
        if (row == null || Current(row) is not { } site) return;
        var editor = Editor(SiteEditorViewModel.FromSite(site, _store.Resolve(site)));
        if (!await _dialogs.EditSiteAsync(editor) || !editor.IsValid) return;
        if (editor.EnsureStagingFolder() is { } error) { await _dialogs.ShowErrorAsync("Site", error); return; }
        _store.Save(editor.Name.Trim(), editor.ToProfile(site.ProfileWithoutSecret), NullIfEmpty(editor.Folder), site.Id, editor.ScreenPort, editor.Kind);
        SaveFolders(site.Id, editor);
        if (!editor.PushAvailable) { Reload(); return; }
        var folder = NullIfEmpty(editor.AiRemoteFolder.Trim());
        _store.UpdateAi(site.Id, editor.AiEnabled, folder);
        if (site.AiEnabled && (!editor.AiEnabled || folder != site.AiRemoteFolder?.Trim()) && _dropAiSite != null) await _dropAiSite(site.Id);
        Reload();
    }

    private void SaveFolders(Guid id, SiteEditorViewModel editor)
    {
        if (!editor.IsPs5) _store.UpdateDropFolder(id, editor.DropFolder.Trim());
        if (editor.IsPs5 && editor.PushAvailable)
            _store.UpdatePush(id, editor.StagingFolder.Trim(), editor.PushTarget.Trim(), editor.PushEnabled, editor.PushVerifyReadBack);
    }

    [RelayCommand]
    private async Task DeleteAsync(SiteRowViewModel? row)
    {
        if (row == null || !await _dialogs.ConfirmAsync("Delete site", $"Delete \"{row.Name}\" and its saved password?")) return;
        _store.Delete(row.Site.Id);
        if (row.Site.AiEnabled && _dropAiSite != null) await _dropAiSite(row.Site.Id);
        Reload();
    }

    [RelayCommand]
    private void Connect(SiteRowViewModel? row)
    {
        if (row != null && Current(row) is { } site) ConnectRequested?.Invoke(site);
    }

    /// <summary>Whether this device can show a remote screen (it has a video decoder).</summary>
    public bool CanViewScreen => _viewScreen != null;

    /// <summary>Views the site host's screen on its screen port. The screen certificate pin is kept apart from the
    /// FTP/SFTP pin (an SFTP host key is not the screen server's certificate); the saved login prefills the sign-in.</summary>
    [RelayCommand]
    private void ViewScreen(SiteRowViewModel? row)
    {
        if (_viewScreen == null || row == null || Current(row) is not { } site) return;
        var profile = _store.Resolve(site);
        var target = new ScreenViewerTarget(site.Name, profile.Host, site.ScreenPort, site.ScreenFingerprint,
            string.IsNullOrEmpty(profile.User) ? null : profile.User, profile.Password, site.ScreenMuted,
            Math.Clamp(site.ScreenVolume, 0, 200), site.Id) { OtherHosts = profile.OtherHosts }; // a hand-edited file can't open the viewer outside 0–200 %
        _viewScreen(target, pin => _store.UpdateScreen(site.Id, fingerprint: pin), muted => _store.UpdateScreen(site.Id, muted: muted),
            volume => _store.UpdateScreen(site.Id, volume: volume));
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
