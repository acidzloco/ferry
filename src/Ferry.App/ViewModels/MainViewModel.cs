using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ferry.App.ViewModels;

public sealed record NavItem(string Key, string Title, string Icon);

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(BrowseViewModel? browse = null, ServerViewModel? server = null, SitesViewModel? sites = null, SettingsViewModel? settings = null,
        RemoteScreenViewModel? screen = null, Func<MainViewModel, OverviewViewModel>? overview = null,
        Ferry.App.Services.PushHub? push = null, Ferry.App.Services.AiHelpersService? ai = null, LogbookViewModel? logbook = null)
    {
        Push = push;
        Ai = ai;
        Logbook = logbook;
        Screen = screen;
        Browse = browse;
        Server = server;
        Sites = sites;
        Settings = settings;
        SelectedPage = Pages[0];
        if (sites != null && browse != null)
            sites.ConnectRequested += async site =>
            {
                Go("browse");
                await browse.ConnectSiteAsync(site);
            };
        Overview = overview?.Invoke(this); // last: it reads the other pages
        Shipyard = new ShipyardViewModel(Overview);
    }

    public OverviewViewModel? Overview { get; }
    public ShipyardViewModel? Shipyard { get; }

    /// <summary>AI helpers (null where this platform has none).</summary>
    public Ferry.App.Services.AiHelpersService? Ai { get; }

    /// <summary>PS5 push services (one per PS5 site with a staging folder).</summary>
    public Ferry.App.Services.PushHub? Push { get; }

    /// <summary>The running app's version for the sidebar.</summary>
    public string VersionText => AppVersionText;

    /// <summary>"v0.6.0" — every Ferry assembly carries the version from Directory.Build.props.</summary>
    public static string AppVersionText { get; } = "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "?");

    /// <summary>The page with this key.</summary>
    public NavItem Page(string key) => Pages.First(p => p.Key == key);

    /// <summary>Shows the page with this key.</summary>
    public void Go(string key) => SelectedPage = Page(key);

    public BrowseViewModel? Browse { get; }
    public ServerViewModel? Server { get; }
    public SitesViewModel? Sites { get; }
    public LogbookViewModel? Logbook { get; }
    public SettingsViewModel? Settings { get; }
    public RemoteScreenViewModel? Screen { get; }

    public ObservableCollection<NavItem> Pages { get; } =
    [
        new("overview", "Overview", "Home"),
        new("browse", "Browse", "Folder"),
        new("server", "Server", "Globe"),
        new("screen", "Remote screen", "ShareScreen"),
        new("sites", "Sites", "Library"),
        new("shipyard", "Shipyard", "Directions"),
        new("logbook", "Logbook", "Document"),
        new("settings", "Settings", "Settings"),
    ];

    [ObservableProperty]
    public partial NavItem SelectedPage { get; set; }

    /// <summary>The view model shown for a page key.</summary>
    public object? PageViewModel(string key) => key switch
    {
        "overview" => Overview,
        "browse" => Browse,
        "server" => Server,
        "sites" => Sites,
        "shipyard" => Shipyard,
        "logbook" => Logbook,
        "settings" => Settings,
        "screen" => Screen,
        _ => null,
    };
}
