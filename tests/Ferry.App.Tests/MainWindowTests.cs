using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using FluentAvalonia.UI.Controls;

namespace Ferry.App.Tests;

public class MainWindowTests
{
    [AvaloniaFact]
    public void MainWindow_shows_six_pages_overview_first()
    {
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var nav = window.GetVisualDescendants().OfType<FANavigationView>().Single();
        var titles = nav.MenuItems.OfType<FANavigationViewItem>().Select(i => i.Content?.ToString()).ToList();
        Assert.Equal(["Overview", "Browse", "Server", "Remote screen", "Sites", "Settings"], titles);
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
}
