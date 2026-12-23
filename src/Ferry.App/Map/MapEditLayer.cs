using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Ferry.App.ViewModels;

namespace Ferry.App.Map;

/// <summary>While the map is edited: a handle on every port, to drag or to move with the arrow keys. Lies exactly over a
/// <see cref="FerryMapControl"/>.</summary>
public sealed class MapEditLayer : Canvas
{
    public const double Handle = 48; // a finger
    private const double KeyStep = 8; // map units

    private readonly Dictionary<Guid, Button> _handles = [];
    private FerryMapControl? _map;
    private MapEditViewModel? _edit;

    /// <summary>Shows the handles when <paramref name="edit"/> is editing; call again when ports or the size change.</summary>
    public void Update(FerryMapControl map, MapEditViewModel? edit)
    {
        (_map, _edit) = (map, edit);
        IsVisible = edit?.IsEditing == true;
        var ports = IsVisible ? map.Scene.Ports : [];
        if (!ports.Select(p => p.Id).ToHashSet().SetEquals(_handles.Keys))
        {
            Children.Clear();
            _handles.Clear();
            foreach (var p in ports) Children.Add(_handles[p.Id] = Make(p.Id));
        }
        var view = map.View;
        foreach (var p in ports) // moved in place: the one being dragged keeps the pointer and the focus
        {
            var handle = _handles[p.Id];
            var text = $"Port of {p.Name}. Drag it, or move it with the arrow keys.";
            AutomationProperties.SetName(handle, text);
            ToolTip.SetTip(handle, p.Name);
            SetLeft(handle, p.At.X * view.Scale + view.OffsetX - Handle / 2);
            SetTop(handle, p.At.Y * view.Scale + view.OffsetY - Handle / 2);
        }
    }

    private Button Make(Guid id)
    {
        var handle = new Button { Classes = { "handle" }, Width = Handle, Height = Handle, MinWidth = 0, MinHeight = 0, Tag = id, Cursor = new Cursor(StandardCursorType.SizeAll) };
        handle.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            handle.Focus();
            e.PreventGestureRecognition(); // a finger here moves the port, not the page under it
            e.Pointer.Capture(handle); // follows the pointer even when it leaves the handle
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        handle.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !ReferenceEquals(e.Pointer.Captured, handle)) return;
            MoveTo(id, e.GetPosition(this));
            e.Handled = true;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        handle.AddHandler(KeyDownEvent, (_, e) =>
        {
            var (x, y) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
            if ((x, y) == (0, 0) || _map is not { } map || map.Scene.Ports.FirstOrDefault(p => p.Id == id) is not { } port) return;
            var view = map.View;
            MoveTo(id, new Point((port.At.X + x * KeyStep) * view.Scale + view.OffsetX, (port.At.Y + y * KeyStep) * view.Scale + view.OffsetY));
            e.Handled = true; // not to the next button
        }, RoutingStrategies.Tunnel);
        return handle;
    }

    /// <summary>Never out of sight: a port stays inside the part of the map that shows.</summary>
    private void MoveTo(Guid id, Point at)
    {
        if (_map is not { } map || map.Bounds.Width < 40 || map.Bounds.Height < 40) return;
        var view = map.View;
        double x = Math.Clamp(at.X, 14, map.Bounds.Width - 14), y = Math.Clamp(at.Y, 14, map.Bounds.Height - 14);
        _edit?.MovePort(id, new MapPoint((x - view.OffsetX) / view.Scale, (y - view.OffsetY) / view.Scale));
    }
}
