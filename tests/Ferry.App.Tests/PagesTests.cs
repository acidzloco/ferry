using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using FluentAvalonia.UI.Controls;

namespace Ferry.App.Tests;

public class PagesTests
{
    private sealed class World : IDisposable
    {
        public TempDir Dir { get; } = new();
        public AppSettings Settings { get; } = new();
        public string? AppliedTheme;
        public MainViewModel Main { get; }

        public World()
        {
            var paths = new AppPaths(Dir.Path);
            var sites = new SiteStore(paths.Sites, new InMemorySecretStore());
            var dialogs = new FakeDialogs();
            var users = new UserStore(paths.Users);
            Main = new MainViewModel(
                new BrowseViewModel(sites, dialogs, new ManualTicker(), () => Settings),
                new ServerViewModel(paths, () => Settings, _ => { }, users, new RecordingDispatcher(), dialogs),
                new SitesViewModel(sites, dialogs),
                new SettingsViewModel(() => Settings, _ => { }, t => AppliedTheme = t),
                new RemoteScreenViewModel(paths, () => Settings, _ => { }, users, new RecordingDispatcher(), dialogs, NullLog.Instance,
                    () => new FakeScreenSource(), () => ["Monitor 1 — 1920×1080"]));
        }

        public void Dispose() => Dir.Dispose();
    }

    /// <summary>Shows the window on Browse (Overview is the start page; these tests are about the other pages).</summary>
    private static MainWindow Show(MainViewModel vm)
    {
        var w = new MainWindow { DataContext = vm };
        w.Show();
        vm.Go("browse");
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static async Task UntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
    }

    [AvaloniaFact]
    public void Every_page_renders_with_its_key_controls()
    {
        using var world = new World();
        var w = Show(world.Main);
        Find<TextBox>(w, "QuickConnectHost");
        Find<FilePaneView>(w, "LocalPane");
        Find<FilePaneView>(w, "RemotePane");
        Find<ListBox>(w, "QueueGrid");

        world.Main.Go("server");
        Dispatcher.UIThread.RunJobs();
        Find<ToggleSwitch>(w, "ServerToggle");
        var startWithWindows = Find<CheckBox>(w, "StartWithWindowsBox");
        Assert.True(Find<CheckBox>(w, "CloseToTrayBox").IsChecked);
        Assert.False(startWithWindows.IsChecked);

        world.Main.Go("screen");
        Assert.Equal("screen", world.Main.SelectedPage.Key);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Off", Find<ComboBox>(w, "ScreenModeBox").SelectedItem is ModeOption m ? m.Title : null);
        Find<TextBox>(w, "ScreenPortBox");
        Assert.Equal("All monitors", Find<ComboBox>(w, "ScreenMonitorBox").SelectedItem);
        Find<Button>(w, "NewCodeButton");
        Find<ItemsControl>(w, "ScreenDevicesList");
        Find<Button>(w, "StopSharingButton");

        world.Main.Go("sites");
        Dispatcher.UIThread.RunJobs();
        Find<ListBox>(w, "SitesList");

        world.Main.Go("settings");
        Dispatcher.UIThread.RunJobs();
        Find<ComboBox>(w, "ThemeBox").SelectedItem = "Light";
        Assert.Equal("Light", world.AppliedTheme);
        Assert.Equal("Light", world.Settings.Theme);

        world.Main.Go("browse");
        Dispatcher.UIThread.RunJobs();
        Find<TextBox>(w, "QuickConnectHost"); // same page instance comes back
    }

    [AvaloniaFact]
    public async Task Drop_on_server_pane_uploads()
    {
        using var world = new World();
        var w = Show(world.Main);
        var page = w.GetVisualDescendants().OfType<BrowsePage>().Single();
        File.WriteAllText(world.Dir.Combine("a.txt"), "a");
        await page.HandleRemoteDropAsync([world.Dir.Combine("a.txt")]);
        Assert.Equal("Connect to a server first", world.Main.Browse!.Error); // reached UploadPathsAsync
    }

    [AvaloniaFact]
    public async Task F5_refreshes_the_focused_pane()
    {
        using var world = new World();
        var w = Show(world.Main);
        var local = world.Main.Browse!.Local;
        await local.NavigateAsync(world.Dir.Path);
        await UntilAsync(() => local.Path == world.Dir.Path);
        File.WriteAllText(world.Dir.Combine("new.txt"), "x");
        Assert.DoesNotContain(local.Entries, e => e.Name == "new.txt");

        Assert.Empty(local.Entries); // empty folder: nothing in the list can take focus
        var pane = Find<FilePaneView>(w, "LocalPane");
        w.Activate();
        Assert.True(pane.Focus());
        w.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
        await UntilAsync(() => local.Entries.Any(e => e.Name == "new.txt"));
    }

    [AvaloniaFact]
    public void Server_toggle_with_no_users_stays_off_and_shows_error()
    {
        using var world = new World();
        var w = Show(world.Main);
        world.Main.Go("server");
        Dispatcher.UIThread.RunJobs();
        var toggle = Find<ToggleSwitch>(w, "ServerToggle");
        toggle.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.False(toggle.IsChecked);
        Assert.Equal("Add a user first", world.Main.Server!.Error);
    }
}
