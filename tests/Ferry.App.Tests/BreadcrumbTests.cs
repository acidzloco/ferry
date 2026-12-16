using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;

namespace Ferry.App.Tests;

public class BreadcrumbTests
{
    [Fact]
    public void Windows_path_splits_into_drive_and_folders()
    {
        Assert.Equal(
            [new("C:", @"C:\"), new("Users", @"C:\Users"), new("x", @"C:\Users\x"), new("Downloads", @"C:\Users\x\Downloads")],
            Breadcrumb.Windows(@"C:\Users\x\Downloads"));
        Assert.Equal(Breadcrumb.Windows(@"C:\Users\x\Downloads"), Breadcrumb.Windows(@"C:\Users\x\Downloads\"));
        Assert.Empty(Breadcrumb.Windows("")); // the drive list ("This PC")
    }

    [Fact]
    public void Network_share_path_starts_at_the_share()
    {
        Assert.Equal(
            [new(@"\\nas\share", @"\\nas\share\"), new("games", @"\\nas\share\games"), new("ps5", @"\\nas\share\games\ps5")],
            Breadcrumb.Windows(@"\\nas\share\games\ps5"));
        Assert.Equal([new Breadcrumb(@"\\nas\share", @"\\nas\share\")], Breadcrumb.Windows(@"\\nas\share\"));
        Assert.All(Breadcrumb.Windows(@"\\nas\share\games"), c => Assert.True(Path.IsPathFullyQualified(c.Path), c.Path));
    }

    [Fact]
    public void Unix_remote_path_starts_at_root()
    {
        Assert.Equal([new("/", "/"), new("data", "/data"), new("games", "/data/games")], Breadcrumb.Unix("/data/games"));
        Assert.Empty(Breadcrumb.Unix("")); // not connected
    }

    [Fact]
    public void Root_alone_is_one_crumb()
    {
        Assert.Equal([new Breadcrumb("/", "/")], Breadcrumb.Unix("/"));
        Assert.Equal([new Breadcrumb("C:", @"C:\")], Breadcrumb.Windows(@"C:\"));
    }

    [Fact]
    public async Task Clicking_a_crumb_navigates_there()
    {
        using var dir = new TempDir();
        var deep = Directory.CreateDirectory(Path.Combine(dir.Path, "a", "b")).FullName;
        var pane = new LocalPaneViewModel(new FakeDialogs());
        Assert.True(await pane.NavigateAsync(deep));
        Assert.Equal("b", pane.Breadcrumbs[^1].Label);

        await pane.GoToCommand.ExecuteAsync(pane.Breadcrumbs[^2]);

        Assert.Equal(Path.Combine(dir.Path, "a"), pane.Path);
        Assert.Equal("a", pane.Breadcrumbs[^1].Label);
    }

    [AvaloniaFact]
    public void Deep_path_fits_900x560()
    {
        var pane = new LocalPaneViewModel(new FakeDialogs())
        {
            Path = @"C:\" + string.Join('\\', Enumerable.Range(1, 40).Select(i => $"folder{i}")),
        };
        var view = new FilePaneView { DataContext = pane };
        var window = new Window { Content = view, Width = 900 / 2.0, Height = 560 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var bar = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CrumbScroller");
        Assert.True(bar.Bounds.Width <= view.Bounds.Width);
        Assert.True(bar.Extent.Width > bar.Viewport.Width, "40 crumbs should overflow and scroll");
        Assert.Equal(bar.Extent.Width - bar.Viewport.Width, bar.Offset.X, 0.5); // scrolled to the end: last crumb visible
        Assert.Equal(40 + 1, view.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("crumb")));
        window.Close();
    }

    [Fact]
    public void Rows_offer_send_get_or_open()
    {
        var file = new FileEntryViewModel("a.txt", @"C:\a.txt", false, 1, null);
        var folder = new FileEntryViewModel("d", @"C:\d", true, 0, null);
        Assert.Equal("Send", new LocalPaneViewModel(new FakeDialogs()).QuickActionText(file));
        Assert.Equal("Open", new LocalPaneViewModel(new FakeDialogs()).QuickActionText(folder));
    }
}
