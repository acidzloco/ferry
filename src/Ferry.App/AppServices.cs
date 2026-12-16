using System.Text.Json;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.App;

/// <summary>Composition root: stores, settings and view models for one running app. Platform heads supply the platform bits.</summary>
public sealed class AppServices
{
    private readonly SettingsStore _settingsStore;

    private AppServices(AppPaths paths, AppSettings settings, SettingsStore store, MainViewModel main)
    {
        Paths = paths;
        Settings = settings;
        _settingsStore = store;
        Main = main;
    }

    public AppPaths Paths { get; }
    public AppSettings Settings { get; }
    public MainViewModel Main { get; }

    public static AppServices Create(AppPaths paths, ISecretStore secrets, IUiDispatcher ui, ITicker ticker, IDialogService dialogs, Action<string> applyTheme)
    {
        Directory.CreateDirectory(paths.Root);
        var store = new SettingsStore(paths.Settings);
        var settings = store.Load();
        applyTheme(settings.Theme);
        var sites = LoadOrReset(paths.Sites, p => new SiteStore(p, secrets));
        var users = LoadOrReset(paths.Users, p => new UserStore(p));
        AppServices? self = null;
        void Save(AppSettings s) => self?._settingsStore.Save(s);
        var main = new MainViewModel(
            new BrowseViewModel(sites, dialogs, ticker, () => settings),
            new ServerViewModel(paths, () => settings, Save, users, ui, dialogs),
            new SitesViewModel(sites, dialogs),
            new SettingsViewModel(() => settings, Save, applyTheme));
        self = new AppServices(paths, settings, store, main);
        return self;
    }

    /// <summary>A damaged file is kept as *.bad and the app starts with an empty list instead of crashing.</summary>
    private static T LoadOrReset<T>(string path, Func<string, T> load)
    {
        try
        {
            return load(path);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            File.Move(path, path + ".bad", overwrite: true);
            return load(path);
        }
    }

    /// <summary>After the window opens: open the last local folder, start the server if asked.</summary>
    public async Task StartAsync()
    {
        var browse = Main.Browse!;
        var start = Settings.LastLocalPath is { } last && Directory.Exists(last)
            ? last
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!await browse.Local.NavigateAsync(start)) await browse.Local.NavigateAsync("");
        await Main.Server!.AutoStartAsync();
    }

    /// <summary>On exit: remember folders, pause transfers, stop the server.</summary>
    public async Task ShutdownAsync()
    {
        var browse = Main.Browse!;
        Settings.LastLocalPath = browse.Local.Path.Length > 0 ? browse.Local.Path : Settings.LastLocalPath;
        _settingsStore.Save(Settings);
        if (browse.Connection.IsConnected) await browse.DisconnectCommand.ExecuteAsync(null);
        await Main.Server!.DisposeAsync();
    }
}
