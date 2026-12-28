using Avalonia;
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
    public void The_coffee_button_opens_the_support_page_and_only_when_pressed()
    {
        using var world = new World();
        var w = new MainWindow { DataContext = world.Main, Width = 900, Height = 560 };
        w.Show();
        world.Main.Go("settings");
        Dispatcher.UIThread.RunJobs();
        var buttons = w.GetVisualDescendants().OfType<SupportButton>().ToList();
        Assert.Equal(["SidebarSupport", "SupportLink"], buttons.Select(b => b.Name).Order());
        foreach (var b in buttons)
        {
            var opened = new List<Uri>();
            b.Open = u => { opened.Add(u); return Task.CompletedTask; };
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(opened);
            b.Focus();
            w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            w.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal("https://buymeacoffee.com/acidz", Assert.Single(opened).AbsoluteUri);
        }
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData("screen")]
    [InlineData("server")]
    [InlineData("sites")]
    [InlineData("settings")]
    [InlineData("browse")]
    public void Page_fits_900x560(string key)
    {
        using var world = new World();
        var w = new MainWindow { DataContext = world.Main, Width = 900, Height = 560 };
        w.Show();
        world.Main.Go(key);
        Dispatcher.UIThread.RunJobs();
        var host = w.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Name == "PageHost");
        if (Environment.GetEnvironmentVariable("FERRY_FIT_SHOTS") is { } fitDir)
            w.CaptureRenderedFrame()?.Save(Path.Combine(fitDir, key + "-900.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        var right = host.Bounds.Width;
        static bool IsInput(Visual v) => v is Button or TextBox or ComboBox or ToggleSwitch or CheckBox;
        var inputs = host.GetVisualDescendants().OfType<Control>()
            .Where(c => IsInput(c) && c.IsEffectivelyVisible && !c.GetVisualAncestors().Any(a => IsInput(a) || a is Avalonia.Controls.Primitives.ScrollBar))
            .Select(c => (Control: c, Rect: new Rect(c.TranslatePoint(new Point(0, 0), host)!.Value, c.Bounds.Size)))
            .ToList();
        static string Label(Control c) => c is ContentControl { Content: string s } ? s : c.Name ?? ToolTip.GetTip(c)?.ToString() ?? c.GetType().Name;
        foreach (var (c, r) in inputs)
        {
            Assert.True(r.Right <= right + 0.5, $"{key}: '{Label(c)}' runs off the page ({r.Right} > {right})");
            var slot = c.Bounds.Width + c.Margin.Left + c.Margin.Right;
            Assert.True(slot + 0.5 >= c.DesiredSize.Width, $"{key}: '{Label(c)}' is squeezed ({slot} < {c.DesiredSize.Width})");
        }
        for (var i = 0; i < inputs.Count; i++)
            for (var j = i + 1; j < inputs.Count; j++)
            {
                var overlap = inputs[i].Rect.Intersect(inputs[j].Rect);
                Assert.True(overlap.Width < 1 || overlap.Height < 1,
                    $"{key}: '{Label(inputs[i].Control)}' overlaps '{Label(inputs[j].Control)}'");
            }
        foreach (var t in host.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
        {
            var x = t.TranslatePoint(new Point(0, 0), host)!.Value.X;
            Assert.True(x >= -0.5, $"{key}: '{t.Text}' starts left of the page");
            Assert.True(t.Bounds.Width >= 1, $"{key}: '{t.Text}' has no room (squeezed to nothing)");
        }
        w.Close();
    }

    [AvaloniaFact]
    public async Task Browse_at_900x560_with_a_transfer_still_shows_files()
    {
        using var world = new World();
        var w = new MainWindow { DataContext = world.Main, Width = 900, Height = 560 };
        w.Show();
        world.Main.Go("browse");
        for (var i = 0; i < 8; i++) File.WriteAllText(world.Dir.Combine($"f{i}.txt"), "x");
        await world.Main.Browse!.Local.NavigateAsync(world.Dir.Path);
        world.Main.Browse.Queue.Rows.Add(new TransferRowViewModel(Guid.NewGuid())); // a transfer is showing
        Dispatcher.UIThread.RunJobs();

        var list = Find<FilePaneView>(w, "LocalPane").GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "List");
        var row = list.GetVisualDescendants().OfType<ListBoxItem>().First().Bounds.Height;
        Assert.True(list.Bounds.Height >= 3 * row, $"only {list.Bounds.Height:0} px for files ({row:0} px rows) under a transfer");
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_row_keeps_its_height_when_its_button_shows()
    {
        using var world = new World();
        var w = Show(world.Main);
        File.WriteAllText(world.Dir.Combine("a.txt"), "x");
        File.WriteAllText(world.Dir.Combine("b.txt"), "x");
        await world.Main.Browse!.Local.NavigateAsync(world.Dir.Path);
        Dispatcher.UIThread.RunJobs();
        var list = Find<FilePaneView>(w, "LocalPane").GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "List");
        var items = list.GetVisualDescendants().OfType<ListBoxItem>().ToList();
        var before = items.Select(i => i.Bounds.Height).ToList();

        list.SelectedIndex = 0; // selected rows show their Send button
        Dispatcher.UIThread.RunJobs();

        Assert.Contains(items[0].GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Send" && b.Opacity > 0.99 && b.IsHitTestVisible);
        Assert.DoesNotContain(items[1].GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Send" && (b.Opacity > 0 || b.IsHitTestVisible));
        Assert.Equal(before, items.Select(i => i.Bounds.Height).ToList());
        w.Close();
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
