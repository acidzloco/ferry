using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Core.Logs;
using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

/// <summary>The Logbook page in the real window: entries, the two filters, the empty state, Clear, and fitting 900x560.</summary>
public class LogbookPageTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 25, 9, 30, 0, TimeSpan.Zero);

    private sealed class World : IDisposable
    {
        public TempDir Dir { get; } = new();
        public AppSettings Settings { get; } = new();
        public FakeDialogs Dialogs { get; } = new();
        public RecordingDispatcher Ui { get; } = new();
        public Logbook Logbook { get; }
        public LogbookViewModel LogbookVm { get; }
        public MainViewModel Main { get; }

        public World(Action<Logbook>? seed = null)
        {
            var paths = new AppPaths(Dir.Path);
            Logbook = new Logbook(paths.Logbook);
            if (seed != null)
            {
                seed(Logbook);
                Logbook.Dispose(); // writes what was queued, so the page loads it from the file
                Logbook = new Logbook(paths.Logbook);
            }
            LogbookVm = new LogbookViewModel(Logbook, Ui, Dialogs);
            var sites = new SiteStore(paths.Sites, new InMemorySecretStore());
            var users = new UserStore(paths.Users);
            Main = new MainViewModel(
                new BrowseViewModel(sites, Dialogs, new ManualTicker(), () => Settings),
                new ServerViewModel(paths, () => Settings, _ => { }, users, Ui, Dialogs),
                new SitesViewModel(sites, Dialogs),
                new SettingsViewModel(() => Settings, _ => { }, _ => { }),
                new RemoteScreenViewModel(paths, () => Settings, _ => { }, users, Ui, Dialogs, NullLog.Instance,
                    () => new FakeScreenSource(), () => ["Monitor 1 — 1920×1080"]),
                logbook: LogbookVm);
        }

        public void Dispose()
        {
            Logbook.Dispose();
            Dir.Dispose();
        }
    }

    private static MainWindow Show(World world)
    {
        var w = new MainWindow { DataContext = world.Main, Width = 900, Height = 560 };
        w.Show();
        world.Main.Go("logbook");
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static int Shown(Control root) => ((IEnumerable)Find<ListBox>(root, "LogbookList").ItemsSource!).Cast<object>().Count();

    private static void SeedFour(Logbook book)
    {
        book.Add(new LogbookEntry(Noon, LogbookKind.Screen, "Pixel 9", "started viewing your screen from 192.168.1.20"));
        book.Add(new LogbookEntry(Noon.AddSeconds(4), LogbookKind.File, "Pixel 9", "upload photo.jpg · 2.0 MB · done", "photo.jpg", 2 << 20, true, true));
        book.Add(new LogbookEntry(Noon.AddSeconds(9), LogbookKind.SignIn, "ali", "signed in to the server from 192.168.1.22"));
        book.Add(new LogbookEntry(Noon.AddSeconds(12), LogbookKind.Refused, "ali", "server sign-in refused · login incorrect"));
    }

    [AvaloniaFact]
    public void The_logbook_page_renders_entries_newest_first_and_filters_by_kind_and_device()
    {
        using var world = new World(SeedFour);
        var w = Show(world);

        Assert.NotNull(w.GetVisualDescendants().OfType<LogbookPage>().Single());
        Assert.Equal(4, Shown(w));
        var kind = Find<ComboBox>(w, "LogbookKindBox");
        var device = Find<ComboBox>(w, "LogbookDeviceBox");
        Find<Button>(w, "ClearLogbookButton");
        Assert.Equal(["All kinds", "Screen", "Control", "Files", "Server sign-in", "Refused"], kind.ItemsSource!.Cast<string>());
        Assert.Equal(["All devices", "ali", "Pixel 9"], device.ItemsSource!.Cast<string>());

        kind.SelectedItem = "Files";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, Shown(w));
        Assert.Equal("Files", world.LogbookVm.SelectedKind);

        kind.SelectedItem = "All kinds";
        device.SelectedItem = "ali";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, Shown(w));

        kind.SelectedItem = "Refused";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, Shown(w));
        Assert.Equal("1 of 4 entries", world.LogbookVm.CountText);
        w.Close();
    }

    [AvaloniaFact]
    public void A_page_with_nothing_yet_says_so()
    {
        using var world = new World();
        var w = Show(world);
        Assert.Equal(0, Shown(w));
        var empty = w.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Nothing here yet") == true);
        Assert.True(empty.IsVisible);
        Assert.True(world.LogbookVm.IsEmpty);
        w.Close();
    }

    [AvaloniaFact]
    public void A_new_entry_shows_up_on_the_open_page()
    {
        using var world = new World(SeedFour);
        var w = Show(world);

        world.LogbookVm.EntryAdded(new LogbookEntry(Noon.AddSeconds(20), LogbookKind.Control, "Pixel 9", "control given · from 192.168.1.20"));
        world.Ui.RunAll();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(5, Shown(w));
        Assert.Equal("control given · from 192.168.1.20", world.LogbookVm.Rows[0].Text);
        Assert.DoesNotContain(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text?.StartsWith("Nothing here yet") == true);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Clear_asks_first_and_empties_the_page_when_answered_yes()
    {
        using var world = new World(SeedFour);
        var w = Show(world);
        var clear = Find<Button>(w, "ClearLogbookButton");
        var command = (IAsyncRelayCommand)clear.Command!;

        world.Dialogs.ConfirmAnswer = false;
        await command.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(world.Dialogs.Confirms);
        Assert.Equal(4, Shown(w));

        world.Dialogs.ConfirmAnswer = true;
        await command.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, world.Dialogs.Confirms.Count);
        Assert.Equal(0, Shown(w));
        var empty = w.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Nothing here yet") == true);
        Assert.True(empty.IsVisible);
        Assert.Equal(["All devices"], world.LogbookVm.Devices);
        w.Close();
    }

    [AvaloniaFact]
    public void The_logbook_page_fits_900x560()
    {
        using var world = new World(SeedFour);
        var w = Show(world);
        var host = w.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Name == "PageHost");
        var right = host.Bounds.Width;
        static bool IsInput(Visual v) => v is Button or TextBox or ComboBox or ToggleSwitch or CheckBox;
        var inputs = host.GetVisualDescendants().OfType<Control>()
            .Where(c => IsInput(c) && c.IsEffectivelyVisible && !c.GetVisualAncestors().Any(a => IsInput(a) || a is Avalonia.Controls.Primitives.ScrollBar))
            .Select(c => (Control: c, Rect: new Rect(c.TranslatePoint(new Point(0, 0), host)!.Value, c.Bounds.Size)))
            .ToList();
        static string Label(Control c) => c is ContentControl { Content: string s } ? s : c.Name ?? c.GetType().Name;
        foreach (var (c, r) in inputs)
        {
            Assert.True(r.Right <= right + 0.5, $"'{Label(c)}' runs off the page ({r.Right} > {right})");
            var slot = c.Bounds.Width + c.Margin.Left + c.Margin.Right;
            Assert.True(slot + 0.5 >= c.DesiredSize.Width, $"'{Label(c)}' is squeezed ({slot} < {c.DesiredSize.Width})");
        }
        for (var i = 0; i < inputs.Count; i++)
            for (var j = i + 1; j < inputs.Count; j++)
            {
                var overlap = inputs[i].Rect.Intersect(inputs[j].Rect);
                Assert.True(overlap.Width < 1 || overlap.Height < 1, $"'{Label(inputs[i].Control)}' overlaps '{Label(inputs[j].Control)}'");
            }
        foreach (var t in host.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
        {
            var x = t.TranslatePoint(new Point(0, 0), host)!.Value.X;
            Assert.True(x >= -0.5, $"'{t.Text}' starts left of the page");
            Assert.True(t.Bounds.Width >= 1, $"'{t.Text}' has no room (squeezed to nothing)");
        }
        Assert.True(Find<ListBox>(w, "LogbookList").Bounds.Height >= 120, "the list has too little room to be useful");
        w.Close();
    }
}
