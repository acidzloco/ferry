using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Ferry.Mobile.Services;
using Ferry.Mobile.Views;

namespace Ferry.Mobile.Tests.TestUtil;

/// <summary>Headless helpers: a phone-sized window over the composition, and what's visible in it.</summary>
public static class Ui
{
    public static Window Phone(MobileComposition app)
    {
        var w = new Window { Width = 412, Height = 915, Content = app.CreateMainView() };
        w.Show();
        w.UpdateLayout();
        return w;
    }

    public static Window Host(Control content, double width = 412, double height = 915)
    {
        var w = new Window { Width = width, Height = height, Content = content };
        w.Show();
        w.UpdateLayout();
        return w;
    }

    /// <summary>Opens a button's ⋮ menu the way a tap does and returns its items as shown.</summary>
    public static IReadOnlyList<MenuItem> OpenMenu(Button button)
    {
        var flyout = Assert.IsType<MenuFlyout>(button.Flyout);
        flyout.ShowAt(button);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(flyout.IsOpen);
        return [.. flyout.Items.OfType<MenuItem>()];
    }

    /// <summary>Taps a menu item (its Click, which runs its Command). A Command binding that didn't resolve inside the
    /// flyout popup is null and a real tap does nothing — that fails here.</summary>
    public static void Tap(MenuItem item)
    {
        Assert.True(item.Command != null, $"'{item.Header}' has no command: its binding didn't resolve in the menu.");
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    public static MenuItem Item(IReadOnlyList<MenuItem> items, string header) => items.Single(i => (i.Header as string) == header);

    public static IReadOnlyList<string> Texts(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    public static IReadOnlyList<Button> Buttons(Visual root) =>
        [.. root.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];

    public static IReadOnlyList<string> ButtonTexts(Visual root) =>
        [.. Buttons(root).Select(b => b.Content as string ?? (b.Content as TextBlock)?.Text ?? "")];

    public static MobileComposition Compose(FakePlatform platform, Func<string, int, string?, Ferry.Screen.Viewer.IScreenConnection>? connect = null,
        TimeProvider? time = null, Func<Ferry.Core.Discovery.IMdnsTransport>? discoveryTransport = null, int? hostPort = null, int? screenPort = null,
        string[]? alive = null) =>
        new(platform, new ImmediateDispatcher(), time, connect, new ManualTicker(),
            discoveryTransport ?? (() => new Ferry.Core.Tests.TestUtil.SilentMdns()), hostPort, screenPort,
            probe: (host, _, _) => Task.FromResult(alive?.Contains(host) == true)); // never the real network
}
