using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ferry.App.ViewModels;

public sealed record NavItem(string Key, string Title, string Icon);

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(BrowseViewModel? browse = null, ServerViewModel? server = null, SitesViewModel? sites = null, SettingsViewModel? settings = null,
        RemoteScreenViewModel? screen = null)
    {
        Screen = screen;
        Browse = browse;
        Server = server;
        Sites = sites;
        Settings = settings;
        SelectedPage = Pages[0];
        if (sites != null && browse != null)
            sites.ConnectRequested += async site =>
            {
                SelectedPage = Pages[0];
                await browse.ConnectSiteAsync(site);
            };
    }

    public BrowseViewModel? Browse { get; }
    public ServerViewModel? Server { get; }
    public SitesViewModel? Sites { get; }
    public SettingsViewModel? Settings { get; }
    public RemoteScreenViewModel? Screen { get; }

    public ObservableCollection<NavItem> Pages { get; } =
    [
        new("browse", "Browse", "Folder"),
        new("server", "Server", "Globe"),
        new("screen", "Remote screen", "ShareScreen"),
        new("sites", "Sites", "Library"),
        new("settings", "Settings", "Settings"),
    ];

    [ObservableProperty]
    public partial NavItem SelectedPage { get; set; }

    /// <summary>The view model shown for a page key.</summary>
    public object? PageViewModel(string key) => key switch
    {
        "browse" => Browse,
        "server" => Server,
        "sites" => Sites,
        "settings" => Settings,
        "screen" => Screen,
        _ => null,
    };
}
