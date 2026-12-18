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

    public static IReadOnlyList<string> Texts(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    public static IReadOnlyList<Button> Buttons(Visual root) =>
        [.. root.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];

    public static IReadOnlyList<string> ButtonTexts(Visual root) =>
        [.. Buttons(root).Select(b => b.Content as string ?? (b.Content as TextBlock)?.Text ?? "")];

    public static MobileComposition Compose(FakePlatform platform, Func<string, int, string?, Ferry.Screen.Viewer.IScreenConnection>? connect = null,
        TimeProvider? time = null) =>
        new(platform, new ImmediateDispatcher(), time, connect, new ManualTicker());
}
