using Avalonia;

namespace Ferry.App.Views;

/// <summary>Where the sharing notice goes: bottom-right of a work area, in physical pixels, at any display scaling.</summary>
public static class BannerPlacement
{
    /// <param name="workingArea">The screen's work area (physical pixels, may start at negative X/Y).</param>
    /// <param name="scaling">The screen's scaling (1.5 = 150%).</param>
    /// <param name="clientSize">The notice's size in device-independent pixels.</param>
    /// <param name="marginDip">Gap to the screen edges, in device-independent pixels.</param>
    public static PixelPoint BottomRight(PixelRect workingArea, double scaling, Size clientSize, int marginDip = 16)
    {
        var size = PixelSize.FromSize(clientSize, scaling);
        var margin = (int)Math.Round(marginDip * scaling);
        var x = Math.Max(workingArea.X, workingArea.Right - size.Width - margin);
        var y = Math.Max(workingArea.Y, workingArea.Bottom - size.Height - margin);
        return new PixelPoint(x, y);
    }

    /// <summary>The wanted corner, moved so that the whole notice stays inside the work area.</summary>
    public static PixelPoint Inside(PixelRect workingArea, PixelPoint wanted, PixelSize size) => new(
        Math.Max(workingArea.X, Math.Min(wanted.X, workingArea.Right - size.Width)),
        Math.Max(workingArea.Y, Math.Min(wanted.Y, workingArea.Bottom - size.Height)));
}
