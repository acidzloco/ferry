using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.ViewModels;

public sealed class SiteRowViewModel(Site site)
{
    public Site Site { get; } = site;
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

    public SitesViewModel(SiteStore store, IDialogService dialogs)
    {
        _store = store;
        _dialogs = dialogs;
        Reload();
    }

    public ObservableCollection<SiteRowViewModel> Sites { get; } = [];

    public event Action<Site>? ConnectRequested;

    public void Reload()
    {
        Sites.Clear();
        foreach (var s in _store.Sites.OrderBy(s => s.Folder ?? "", StringComparer.OrdinalIgnoreCase)
                     .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            Sites.Add(new SiteRowViewModel(s));
    }

    [RelayCommand]
    private Task AddAsync() => CreateAsync(SiteEditorViewModel.New());

    [RelayCommand]
    private Task AddPs5Async() => CreateAsync(SiteEditorViewModel.Ps5());

    private async Task CreateAsync(SiteEditorViewModel editor)
    {
        if (!await _dialogs.EditSiteAsync(editor) || !editor.IsValid) return;
        _store.Save(editor.Name.Trim(), editor.ToProfile(null), NullIfEmpty(editor.Folder));
        Reload();
    }

    /// <summary>The site as stored now: a pin or last folders may have been saved since the list was loaded.</summary>
    private Site? Current(SiteRowViewModel row) => _store.Sites.FirstOrDefault(s => s.Id == row.Site.Id);

    [RelayCommand]
    private async Task EditAsync(SiteRowViewModel? row)
    {
        if (row == null || Current(row) is not { } site) return;
        var editor = SiteEditorViewModel.FromProfile(site.Name, _store.Resolve(site), site.Folder);
        if (!await _dialogs.EditSiteAsync(editor) || !editor.IsValid) return;
        _store.Save(editor.Name.Trim(), editor.ToProfile(site.ProfileWithoutSecret), NullIfEmpty(editor.Folder), site.Id);
        Reload();
    }

    [RelayCommand]
    private async Task DeleteAsync(SiteRowViewModel? row)
    {
        if (row == null || !await _dialogs.ConfirmAsync("Delete site", $"Delete \"{row.Name}\" and its saved password?")) return;
        _store.Delete(row.Site.Id);
        Reload();
    }

    [RelayCommand]
    private void Connect(SiteRowViewModel? row)
    {
        if (row != null && Current(row) is { } site) ConnectRequested?.Invoke(site);
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
