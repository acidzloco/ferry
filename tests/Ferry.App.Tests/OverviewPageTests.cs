using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Views;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

public class OverviewPageTests
{
    private static MainWindow Show(OverviewViewModelTests.World w, double width = 1280, double height = 800)
    {
        var window = new MainWindow { DataContext = w.Main, Width = width, Height = height };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static IEnumerable<string> Texts(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "");

    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    [AvaloniaFact]
    public void Overview_shows_this_pc_and_the_saved_devices()
    {
        using var w = new OverviewViewModelTests.World(OverviewViewModelTests.SeedThree);
        var window = Show(w);
        var page = window.GetVisualDescendants().OfType<OverviewPage>().Single();
        var texts = Texts(page).ToList();
        Assert.Contains("Your devices", texts);
        Assert.Contains("RIG-4090", texts);
        Assert.Contains("Server off", texts);
        foreach (var name in new[] { "Rig", "PS5", "Phone" }) Assert.Contains(name, texts);
        Assert.Contains("AI helpers are off", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void With_no_devices_it_offers_to_add_one()
    {
        using var w = new OverviewViewModelTests.World();
        var window = Show(w);
        var page = window.GetVisualDescendants().OfType<OverviewPage>().Single();
        Assert.Contains("No devices yet", Texts(page));
        Assert.False(Named<ItemsControl>(page, "DevicesList").IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Overview_fits_the_minimum_window()
    {
        using var w = new OverviewViewModelTests.World(s =>
        {
            OverviewViewModelTests.SeedThree(s);
            s.Save(new string('W', 60), new ConnectionProfile("192.168.1.99", 2121, Protocol.Ftp, "u"));
        });
        var window = Show(w, 900, 560);
        var page = window.GetVisualDescendants().OfType<OverviewPage>().Single();
        var pageRight = page.Bounds.Width;
        foreach (var b in page.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
        {
            Assert.True(b.Bounds.Width + 0.5 >= b.DesiredSize.Width, $"'{b.Content}' is squeezed");
            var right = b.TranslatePoint(new Point(b.Bounds.Width, 0), page)!.Value.X;
            Assert.True(right <= pageRight + 0.5, $"'{b.Content}' runs off the page ({right} > {pageRight})");
        }
        var longName = page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == new string('W', 60));
        Assert.Equal(TextTrimming.CharacterEllipsis, longName.TextTrimming);
        Assert.True(longName.TranslatePoint(new Point(longName.Bounds.Width, 0), page)!.Value.X <= pageRight + 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void Ps5_push_card_fits_the_minimum_window()
    {
        string? staged = null;
        using var w = new OverviewViewModelTests.World(s =>
        {
            OverviewViewModelTests.SeedThree(s);
            var ps5 = s.Sites.Single(x => x.Kind == SiteKind.PS5);
            var folder = Path.Combine(Path.GetTempPath(), "ferry-app-" + Guid.NewGuid().ToString("N"), "PS5");
            Directory.CreateDirectory(folder);
            staged = Path.Combine(folder, "a-very-long-game-name-that-will-not-fit-the-card-CUSA00000-v1.02.pkg");
            File.WriteAllBytes(staged, new byte[100]);
            s.UpdatePush(ps5.Id, folder, "/data/ferry", enabled: false, verifyReadBack: false); // off: no network
        }, withPush: true);
        try
        {
            w.Push!.OnServerWrite(new Ferry.Core.Server.FileWriteEvent(staged!, Ferry.Core.Server.FileWriteStage.Incomplete));
            w.Overview.Refresh();
            var window = Show(w, 900, 560);
            var page = window.GetVisualDescendants().OfType<OverviewPage>().Single();
            var panel = page.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PushPanel" && b.IsEffectivelyVisible);
            Assert.Contains("Push off", Texts(panel));
            Assert.Contains(panel.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Push anyway" && b.IsEffectivelyVisible);
            var pageRight = page.Bounds.Width;
            foreach (var c in panel.GetVisualDescendants().OfType<Control>().Where(c => c is Button or CheckBox && c.IsEffectivelyVisible))
            {
                var label = (c as ContentControl)?.Content;
                Assert.True(c.Bounds.Width + 0.5 >= c.DesiredSize.Width, $"'{label}' is squeezed");
                Assert.True(c.TranslatePoint(new Point(c.Bounds.Width, 0), page)!.Value.X <= pageRight + 0.5, $"'{label}' runs off the page");
            }
            window.Close();
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(staged!))!, true);
        }
    }

    [AvaloniaFact]
    public void Sidebar_shows_network_server_and_version()
    {
        using var w = new OverviewViewModelTests.World();
        var window = Show(w);
        Assert.Equal("Tailscale 100.101.102.103", Named<TextBlock>(window, "SidebarNetwork").Text);
        Assert.Equal("Server off", Named<TextBlock>(window, "SidebarServer").Text);
        Assert.StartsWith("v", Named<TextBlock>(window, "SidebarVersion").Text);
        window.Close();
    }
}
