using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Ferry.App.ViewModels;

namespace Ferry.App.Views;

/// <summary>
/// Always-on-top notice while someone views this PC's screen (also when no approval dialog was shown). It can be dragged
/// out of the way and made small, but not hidden: whoever sits at this PC must be able to see that it is being watched.
/// It opens to full size again when somebody new watches or gets control.
/// </summary>
public partial class SharingBannerWindow : Window
{
    private readonly HashSet<Guid> _watching = [], _controlling = [];
    private PixelPoint? _grab;    // pointer minus window corner while dragging
    private PixelPoint? _corner;  // bottom-right corner the user dragged it to; null = the usual place

    public SharingBannerWindow()
    {
        InitializeComponent();
        // The real size is only known after layout (SizeToContent), and the scaling can change when the
        // display settings do: place it again each time, bottom-right of the main screen above the taskbar.
        SizeChanged += (_, _) => Place();
        ScalingChanged += (_, _) => Place();
        Frame.PointerPressed += OnPressed;
        Frame.PointerMoved += OnMoved;
        Frame.PointerReleased += (_, _) => _grab = null;
        Frame.PointerCaptureLost += (_, _) => _grab = null;
    }

    public bool IsSmall { get; private set; }

    /// <summary>Who watches or controls may have changed: somebody new opens the full notice again.</summary>
    public void Refresh(RemoteScreenViewModel screen)
    {
        var watching = screen.Viewers.Select(v => v.Id).ToHashSet();
        var controlling = screen.Viewers.Where(v => v.HasControl).Select(v => v.Id).ToHashSet();
        if (!watching.IsSubsetOf(_watching) || !controlling.IsSubsetOf(_controlling)) SetSmall(false);
        _watching.Clear();
        _watching.UnionWith(watching);
        _controlling.Clear();
        _controlling.UnionWith(controlling);
        SmallText.Text = controlling.Count > 0 ? "Controlled" : $"{Math.Max(1, watching.Count)} watching";
    }

    private void OnShrink(object? sender, RoutedEventArgs e) => SetSmall(true);

    private void OnExpand(object? sender, RoutedEventArgs e) => SetSmall(false);

    private void SetSmall(bool small)
    {
        IsSmall = small;
        SmallNotice.IsVisible = small;
        FullNotice.IsVisible = !small;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _grab = this.PointToScreen(e.GetPosition(this)) - Position;
        e.Pointer.Capture(Frame);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_grab is not { } grab) return;
        var pointer = this.PointToScreen(e.GetPosition(this));
        if ((Screens?.ScreenFromPoint(pointer) ?? Screens?.Primary) is not { } screen) return;
        var size = PixelSize.FromSize(FrameSize ?? ClientSize, RenderScaling);
        var at = BannerPlacement.Inside(screen.WorkingArea, pointer - grab, size);
        if (at == Position) return;
        Position = at;
        _corner = new PixelPoint(at.X + size.Width, at.Y + size.Height);
    }

    private void Place()
    {
        if (Screens?.Primary is not { } primary || ClientSize.Width <= 0) return;
        // Position is the outer corner: measure the outer size (same as the client size with no decorations).
        var outer = FrameSize ?? ClientSize;
        if (_corner is { } corner && Screens.ScreenFromPoint(corner - new PixelPoint(1, 1)) is { } screen)
        {
            // Keep the corner it was dragged to, so growing and shrinking doesn't move it away.
            var size = PixelSize.FromSize(outer, screen.Scaling);
            Position = BannerPlacement.Inside(screen.WorkingArea, corner - new PixelPoint(size.Width, size.Height), size);
            return;
        }
        Position = BannerPlacement.BottomRight(primary.WorkingArea, primary.Scaling, outer);
    }
}
