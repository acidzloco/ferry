using Avalonia;
using Avalonia.Controls;

namespace Ferry.App.Views;

/// <summary>Always-on-top notice while someone views this PC's screen (also when no approval dialog was shown).</summary>
public partial class SharingBannerWindow : Window
{
    public SharingBannerWindow()
    {
        InitializeComponent();
        // The real size is only known after layout (SizeToContent), and the scaling can change when the
        // display settings do: place it again each time, bottom-right of the main screen above the taskbar.
        SizeChanged += (_, _) => Place();
        ScalingChanged += (_, _) => Place();
    }

    private void Place()
    {
        if (Screens?.Primary is not { } screen || ClientSize.Width <= 0) return;
        // Position is the outer corner: measure the outer size (same as the client size with no decorations).
        Position = BannerPlacement.BottomRight(screen.WorkingArea, screen.Scaling, FrameSize ?? ClientSize);
    }
}
