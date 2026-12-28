using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Views;

/// <summary>
/// The remote picture: fits the page; pinch zooms 1×–4× around the fingers, one finger drags when zoomed, double-tap fits.
/// <see cref="Show"/> copies the frame into the bitmap before it returns: the decoder reuses its buffers.
/// </summary>
public sealed class ZoomPanImage : Control
{
    public static readonly StyledProperty<bool> ControlActiveProperty =
        AvaloniaProperty.Register<ZoomPanImage, bool>(nameof(ControlActive));

    public const double MaxZoom = 4;
    private const double TrackpadSensitivity = 1.4;
    private double _pinchStart = 1;
    private double _zoomAtPinchStart = 1;
    private Point? _dragFrom;
    private Point? _cursor;
    private Point _pressStart;
    private bool _moved;
    private bool _pinchUsed;

    private static readonly Pen TileBorder = new(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1);

    public bool TrackpadMode { get; set; } = true;
    public bool NormalizedGrid { get; set; }
    public MonitorList? MonitorList { get; set; }

    public ZoomPanImage()
    {
        ClipToBounds = true;
        GestureRecognizers.Add(new PinchGestureRecognizer());
        AddHandler(PinchEvent, OnPinch);
        AddHandler(PinchEndedEvent, (_, _) => _pinchStart = 0);
        DoubleTapped += OnDoubleTapped;
    }

    public bool ControlActive
    {
        get => GetValue(ControlActiveProperty);
        set => SetValue(ControlActiveProperty, value);
    }

    public event Action<PointerAction, double, double, double, double, Ferry.Screen.Protocol.MouseButton>? PointerInput;
    public event Action<int>? TileDoubleTapped;

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Zoom > 1)
        {
            Fit();
            return;
        }
        if (NormalizedGrid && MonitorList != null && Bitmap != null
            && NormalizedGridLayout.Compute(MonitorList, Bounds.Width, Bounds.Height, Bitmap.PixelSize.Width, Bitmap.PixelSize.Height) is { } layout)
        {
            var pt = e.GetPosition(this);
            if (layout.HitTest(pt.X, pt.Y) is { } tile)
            {
                TileDoubleTapped?.Invoke(tile.Monitor.Index);
                e.Handled = true;
            }
        }
    }

    public WriteableBitmap? Bitmap { get; private set; }
    public double Zoom { get; private set; } = 1;
    /// <summary>How far the zoomed picture is moved from centred, in view pixels.</summary>
    public Vector Offset { get; private set; }

    /// <summary>Copies the picture in (synchronously) and redraws.</summary>
    public void Show(DecodedFrame frame)
    {
        if (Bitmap == null || Bitmap.PixelSize.Width != frame.Width || Bitmap.PixelSize.Height != frame.Height)
        {
            Bitmap?.Dispose();
            Bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        using (var fb = Bitmap.Lock())
        {
            var row = frame.Width * 4;
            for (var y = 0; y < frame.Height; y++)
                Marshal.Copy(frame.Bgra, y * row, fb.Address + y * fb.RowBytes, row);
        }
        InvalidateVisual();
    }

    /// <summary>The BGRA bytes of one bitmap pixel (tests).</summary>
    internal byte[] PixelAt(int x, int y)
    {
        var px = new byte[4];
        using var fb = Bitmap!.Lock();
        Marshal.Copy(fb.Address + y * fb.RowBytes + x * 4, px, 0, 4);
        return px;
    }

    /// <summary>Zooms by <paramref name="factor"/> keeping the point under <paramref name="center"/> (view coordinates) in place.</summary>
    public void ZoomBy(double factor, Point center)
    {
        var zoom = Math.Clamp(Zoom * factor, 1, MaxZoom);
        var mid = new Point(Bounds.Width / 2, Bounds.Height / 2);
        // The picture point under the finger stays under it: offset' = c - (c - mid - offset) * zoom'/zoom - mid
        var rel = center - mid - Offset;
        Offset = (Vector)(center - mid) - rel * (zoom / Zoom);
        Zoom = zoom;
        Clamp();
        InvalidateVisual();
    }

    public void PanBy(Vector delta)
    {
        if (Zoom <= 1) return;
        Offset += delta;
        Clamp();
        InvalidateVisual();
    }

    public void Fit()
    {
        Zoom = 1;
        Offset = default;
        InvalidateVisual();
    }

    private Rect Fitted()
    {
        if (Bitmap == null || Bounds.Width <= 0 || Bounds.Height <= 0) return default;
        var scale = Math.Min(Bounds.Width / Bitmap.PixelSize.Width, Bounds.Height / Bitmap.PixelSize.Height);
        var size = new Size(Bitmap.PixelSize.Width * scale, Bitmap.PixelSize.Height * scale);
        return new Rect(new Point((Bounds.Width - size.Width) / 2, (Bounds.Height - size.Height) / 2), size);
    }

    private void Clamp()
    {
        if (Zoom <= 1) { Offset = default; return; }
        var fit = Fitted();
        var maxX = Math.Max(0, (fit.Width * Zoom - Bounds.Width) / 2);
        var maxY = Math.Max(0, (fit.Height * Zoom - Bounds.Height) / 2);
        Offset = new Vector(Math.Clamp(Offset.X, -maxX, maxX), Math.Clamp(Offset.Y, -maxY, maxY));
    }

    private void OnPinch(object? sender, PinchEventArgs e)
    {
        _pinchUsed = true;
        if (_pinchStart == 0) { _pinchStart = e.Scale; _zoomAtPinchStart = Zoom; }
        var origin = e.ScaleOrigin.X <= 1 && e.ScaleOrigin.Y <= 1
            ? new Point(e.ScaleOrigin.X * Bounds.Width, e.ScaleOrigin.Y * Bounds.Height) // relative origin
            : e.ScaleOrigin;
        ZoomBy(_zoomAtPinchStart * (e.Scale / _pinchStart) / Zoom, origin);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _pressStart = e.GetPosition(this);
        _dragFrom = _pressStart;
        _moved = false;
        _pinchUsed = false;
    }

    private Point ToUnzoomed(Point viewPos)
    {
        if (Zoom <= 1) return viewPos;
        var mid = new Point(Bounds.Width / 2, Bounds.Height / 2);
        return mid + (viewPos - mid - Offset) / Zoom;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is not { } from) return;
        var now = e.GetPosition(this);
        var dist = now - _pressStart;
        if (Math.Abs(dist.X) >= 8 || Math.Abs(dist.Y) >= 8) _moved = true;
        if (ControlActive && _moved && !_pinchUsed)
        {
            if (TrackpadMode)
            {
                var scale = TrackpadSensitivity / Math.Max(1, Zoom);
                var cur = _cursor ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
                var next = new Point(
                    Math.Clamp(cur.X + (now.X - from.X) * scale, 0, Bounds.Width),
                    Math.Clamp(cur.Y + (now.Y - from.Y) * scale, 0, Bounds.Height));
                _cursor = next;
                PointerInput?.Invoke(PointerAction.Move, next.X, next.Y, Bounds.Width, Bounds.Height, Ferry.Screen.Protocol.MouseButton.Left);
            }
            else if (Zoom > 1)
            {
                PanBy(now - from);
            }
            else
            {
                _cursor = now;
                PointerInput?.Invoke(PointerAction.Move, now.X, now.Y, Bounds.Width, Bounds.Height, Ferry.Screen.Protocol.MouseButton.Left);
            }
        }
        else if (Zoom > 1)
        {
            PanBy(now - from);
        }
        _dragFrom = now;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ControlActive && !_moved && !_pinchUsed)
        {
            var pos = TrackpadMode
                ? (_cursor ??= new Point(Bounds.Width / 2, Bounds.Height / 2))
                : ToUnzoomed(e.GetPosition(this));
            PointerInput?.Invoke(PointerAction.Move, pos.X, pos.Y, Bounds.Width, Bounds.Height, Ferry.Screen.Protocol.MouseButton.Left);
            PointerInput?.Invoke(PointerAction.Down, pos.X, pos.Y, Bounds.Width, Bounds.Height, Ferry.Screen.Protocol.MouseButton.Left);
            PointerInput?.Invoke(PointerAction.Up, pos.X, pos.Y, Bounds.Width, Bounds.Height, Ferry.Screen.Protocol.MouseButton.Left);
        }
        _dragFrom = null;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (Bitmap == null) return;
        if (NormalizedGrid && MonitorList != null
            && NormalizedGridLayout.Compute(MonitorList, Bounds.Width, Bounds.Height, Bitmap.PixelSize.Width, Bitmap.PixelSize.Height) is { } layout)
        {
            var mid = new Point(Bounds.Width / 2, Bounds.Height / 2);
            foreach (var tile in layout.Tiles)
            {
                var src = new Rect(tile.Source.X, tile.Source.Y, tile.Source.Width, tile.Source.Height);
                var dx = (tile.Dest.X - mid.X) * Zoom + mid.X + Offset.X;
                var dy = (tile.Dest.Y - mid.Y) * Zoom + mid.Y + Offset.Y;
                var dst = new Rect(dx, dy, tile.Dest.Width * Zoom, tile.Dest.Height * Zoom);
                context.DrawImage(Bitmap, src, dst);
                context.DrawRectangle(null, TileBorder, dst);
            }
            return;
        }
        var fit = Fitted();
        var size = new Size(fit.Width * Zoom, fit.Height * Zoom);
        var topLeft = new Point((Bounds.Width - size.Width) / 2 + Offset.X, (Bounds.Height - size.Height) / 2 + Offset.Y);
        context.DrawImage(Bitmap, new Rect(Bitmap.Size), new Rect(topLeft, size));
    }
}
