using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using FluentAvalonia.UI.Controls;

namespace Ferry.App.Tests;

public class MainWindowTests
{
    [AvaloniaFact]
    public void MainWindow_shows_its_pages_overview_first()
    {
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var nav = window.GetVisualDescendants().OfType<FANavigationView>().Single();
        var titles = nav.MenuItems.OfType<FANavigationViewItem>().Select(i => i.Content?.ToString()).ToList();
        Assert.Equal(["Overview", "Browse", "Server", "Remote screen", "Sites", "Shipyard", "Logbook", "Settings"], titles);
        Assert.Equal("overview", vm.SelectedPage.Key);
        Assert.Equal("Overview", (nav.SelectedItem as FANavigationViewItem)?.Content?.ToString());
    }

    [AvaloniaFact]
    public void Clicking_a_page_updates_view_model()
    {
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var nav = window.GetVisualDescendants().OfType<FANavigationView>().Single();
        nav.SelectedItem = nav.MenuItems.OfType<FANavigationViewItem>().Single(i => (string?)i.Tag == "server");
        Assert.Equal("server", vm.SelectedPage.Key);
    }

    [AvaloniaFact]
    public void Sidebar_shows_the_Ferry_logo_mark()
    {
        var window = new MainWindow { DataContext = new MainViewModel() };
        window.Show();
        var mark = window.GetVisualDescendants().OfType<Image>().Single(i => i.Name == "FerryMark");
        Assert.Equal(28, mark.Width);
        Assert.Equal(28, mark.Height);
        Assert.Equal(Stretch.Uniform, mark.Stretch);
        Assert.NotNull(mark.Source); // Assets/ferry.png loaded
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "F"); // the old letter tile
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Ferry");
    }
}
