using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Ferry.App.Views;

/// <summary>Opens the crew's support page in the browser when pressed. Ferry itself contacts nobody: no picture, counter or
/// check is loaded from there.</summary>
public sealed class SupportButton : Button
{
    public static readonly Uri Page = new("https://buymeacoffee.com/acidz");

    /// <summary>How the page is opened (tests replace it).</summary>
    internal Func<Uri, Task>? Open { get; set; }

    public SupportButton()
    {
        Content = "☕ Buy the crew a coffee";
        ToolTip.SetTip(this, Page.Host + Page.AbsolutePath);
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override async void OnClick()
    {
        base.OnClick();
        try
        {
            if (Open is { } open) await open(Page);
            else if (TopLevel.GetTopLevel(this) is { } top) await top.Launcher.LaunchUriAsync(Page);
        }
        catch (Exception) { /* no browser: nothing to open it with */ }
    }
}
