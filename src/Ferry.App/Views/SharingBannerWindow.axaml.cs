using Avalonia;
using Avalonia.Controls;

namespace Ferry.App.Views;

/// <summary>Always-on-top notice while someone views this PC's screen (also when no approval dialog was shown).</summary>
public partial class SharingBannerWindow : Window
{
    public SharingBannerWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            // Bottom-right of the main screen's work area, above the taskbar.
            if (Screens?.Primary is not { } screen) return;
            var area = screen.WorkingArea;
            var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
            Position = new PixelPoint(area.Right - size.Width - 16, area.Bottom - size.Height - 16);
        };
    }
}
