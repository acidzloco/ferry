using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Ferry.Mobile.ViewModels;

namespace Ferry.Mobile.Views;

/// <summary>Phone | Remote files. Tap = open / select; long-press (or a mouse right-click) = multi-select; long-press and
/// move = drag the selected phone files to a device in the strip on top.</summary>
public partial class FilesView : UserControl
{
    public static readonly Avalonia.Data.Converters.IValueConverter OnlineOpacity =
        new Avalonia.Data.Converters.FuncValueConverter<bool, double>(on => on ? 1 : 0.45);

    private const double DragStart = 12;
    private Point _pressed;
    private bool _held;

    public FilesView()
    {
        InitializeComponent();
        // Before the list sees them: after a long press a move is a drag, not a scroll.
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        PointerCaptureLost += (_, e) => { if (ReferenceEquals(e.Source, this)) End(null); };
    }

    private FilesViewModel? Vm => DataContext as FilesViewModel;

    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is EntryRow row) Vm?.Tap(row.Entry);
    }

    private void OnRowHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState != HoldingState.Started || (sender as Control)?.DataContext is not EntryRow row) return;
        Vm?.LongPress(row.Entry);
        _held = true;
    }

    private void OnRowContext(object? sender, ContextRequestedEventArgs e)
    {
        if ((sender as Control)?.DataContext is EntryRow row) Vm?.LongPress(row.Entry);
        e.Handled = true;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _held = false;
        _pressed = e.GetPosition(this);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_held || Vm is not { } vm) return;
        e.PreventGestureRecognition();
        var at = e.GetPosition(this);
        if (!vm.IsDragging)
        {
            var d = at - _pressed;
            if (Math.Abs(d.X) + Math.Abs(d.Y) < DragStart || !vm.BeginDrag()) return;
            e.Pointer.Capture(this);
        }
        Ghost.RenderTransform = new TranslateTransform(at.X - 40, at.Y - 60);
        vm.DragOver(DeviceAt(at));
        e.Handled = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (Vm is not { IsDragging: true }) { _held = false; return; }
        End(DeviceAt(e.GetPosition(this)));
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void End(HomeDeviceViewModel? target)
    {
        _held = false;
        if (Vm is { IsDragging: true } vm) _ = vm.EndDragAsync(target);
    }

    private HomeDeviceViewModel? DeviceAt(Point at) => Strip.GetVisualDescendants().OfType<Border>()
        .FirstOrDefault(b => b.Classes.Contains("drop") && b.TranslatePoint(default, this) is { } p && new Rect(p, b.Bounds.Size).Contains(at))
        ?.DataContext as HomeDeviceViewModel;
}
