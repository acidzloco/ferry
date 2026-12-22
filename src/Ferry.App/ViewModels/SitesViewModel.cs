using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.ViewModels;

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

    /// <param name="viewScreen">Opens a remote-screen viewer (target, save-the-pin, save-the-mute); null where viewing isn't available.</param>
    /// <param name="dropAiSite">An AI site was unticked, moved to another folder or deleted: close its AI connection and
    /// cancel its queued AI transfers.</param>
    /// <param name="pushAvailable">False on the phone: the editor hides Push / staging / AI and saving leaves them as they are.</param>
    public SitesViewModel(SiteStore store, IDialogService dialogs, Action<ScreenViewerTarget, Action<string>, Action<bool>, Action<int>>? viewScreen = null,
        Func<Guid, Task>? dropAiSite = null, bool pushAvailable = true, IAppLauncher? launcher = null)
    {
        _pushAvailable = pushAvailable;
        _store = store;
        _dialogs = dialogs;
        _viewScreen = viewScreen;
        _dropAiSite = dropAiSite;
        _launcher = launcher ?? NoAppLauncher.Instance;
        Reload();
    }

    public ObservableCollection<SiteRowViewModel> Sites { get; } = [];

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
        SavePush(site.Id, editor);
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
        SavePush(site.Id, editor);
        if (!editor.PushAvailable) { Reload(); return; }
        var folder = NullIfEmpty(editor.AiRemoteFolder.Trim());
        _store.UpdateAi(site.Id, editor.AiEnabled, folder);
        if (site.AiEnabled && (!editor.AiEnabled || folder != site.AiRemoteFolder?.Trim()) && _dropAiSite != null) await _dropAiSite(site.Id);
        Reload();
    }

    private void SavePush(Guid id, SiteEditorViewModel editor)
    {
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
            Math.Clamp(site.ScreenVolume, 0, 200)); // a hand-edited file can't open the viewer outside 0–200 %
        _viewScreen(target, pin => _store.UpdateScreen(site.Id, fingerprint: pin), muted => _store.UpdateScreen(site.Id, muted: muted),
            volume => _store.UpdateScreen(site.Id, volume: volume));
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
