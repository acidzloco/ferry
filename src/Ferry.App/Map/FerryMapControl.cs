using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Ferry.App.Map;

/// <summary>
/// Draws a <see cref="MapScene"/>. Sea and land are drawn once into a bitmap per size, theme and picture; only routes,
/// ports, ferries and rings are drawn each frame. The frame timer exists only while something moves in sight.
/// </summary>
public sealed class FerryMapControl : Control
{
    public static readonly StyledProperty<MapScene> SceneProperty =
        AvaloniaProperty.Register<FerryMapControl, MapScene>(nameof(Scene), MapScene.Empty);
    public static readonly StyledProperty<Bitmap?> BackdropProperty =
        AvaloniaProperty.Register<FerryMapControl, Bitmap?>(nameof(Backdrop));
    public static readonly StyledProperty<bool> FitWidthModeProperty =
        AvaloniaProperty.Register<FerryMapControl, bool>(nameof(FitWidthMode));
    public static readonly StyledProperty<bool> AnimateProperty =
        AvaloniaProperty.Register<FerryMapControl, bool>(nameof(Animate), true);
    public static readonly StyledProperty<int> FrameRateProperty =
        AvaloniaProperty.Register<FerryMapControl, int>(nameof(FrameRate), 30);
    public static readonly StyledProperty<bool> ShowNamesProperty =
        AvaloniaProperty.Register<FerryMapControl, bool>(nameof(ShowNames), true);

    private const double RingSeconds = 1.4;
    private const double EasePerSecond = 4;
    private static readonly Lazy<(Geometry Malaysia, Geometry Neighbours)> Coast = new(() =>
        (Geometry.Parse(MalaysiaMap.Paths.Malaysia), Geometry.Parse(MalaysiaMap.Paths.Neighbours)));

    private readonly Dictionary<Guid, double> _shown = [];
    private readonly List<(MapPoint At, double Age)> _rings = [];
    private RenderTargetBitmap? _land;
    private (PixelSize Size, object Theme, Bitmap? Picture, bool Fit, bool Names) _landKey;
    private DispatcherTimer? _timer;
    private long _lastTick;
    private double _clock;
    private Window? _window;

    static FerryMapControl()
    {
        AffectsRender<FerryMapControl>(SceneProperty, BackdropProperty, FitWidthModeProperty, ShowNamesProperty);
    }

    public FerryMapControl()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public MapScene Scene { get => GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    /// <summary>The owner's own picture instead of Malaysia.</summary>
    public Bitmap? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }
    /// <summary>The whole width fits (phone) instead of filling the control (PC).</summary>
    public bool FitWidthMode { get => GetValue(FitWidthModeProperty); set => SetValue(FitWidthModeProperty, value); }
    /// <summary>Off: ferries stand at their real position and move only when it changes.</summary>
    public bool Animate { get => GetValue(AnimateProperty); set => SetValue(AnimateProperty, value); }
    public int FrameRate { get => GetValue(FrameRateProperty); set => SetValue(FrameRateProperty, value); }
    /// <summary>Port and region names. Off: only the gold port's name.</summary>
    public bool ShowNames { get => GetValue(ShowNamesProperty); set => SetValue(ShowNamesProperty, value); }

    /// <summary>How map space lies in this control now.</summary>
    public MapView View => FitWidthMode ? MapLayout.FitWidth(Bounds.Width, Bounds.Height) : MapLayout.Cover(Bounds.Width, Bounds.Height);
    public event Action? ViewChanged;

    internal int LandBuilds { get; private set; }
    internal bool IsRunning => _timer != null;
    internal int Rings => _rings.Count;
    internal double? ShownProgress(Guid ferry) => _shown.TryGetValue(ferry, out var p) ? p : null;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SceneProperty) OnScene(change.GetOldValue<MapScene>(), change.GetNewValue<MapScene>());
        if (change.Property == BoundsProperty || change.Property == FitWidthModeProperty) ViewChanged?.Invoke();
        if (change.Property == SceneProperty || change.Property == AnimateProperty || change.Property == IsVisibleProperty
            || change.Property == FrameRateProperty) UpdateTimer();
    }

    private void OnScene(MapScene old, MapScene now)
    {
        var ids = now.Ferries.Select(f => f.Id).ToHashSet();
        foreach (var gone in old.Ferries.Where(f => !ids.Contains(f.Id)))
        {
            _shown.Remove(gone.Id);
            if (Animate && now.Arrived?.Contains(gone.Id) == true && now.Ports.FirstOrDefault(p => p.Id == gone.To) is { } port)
                _rings.Add((port.At, 0));
        }
        foreach (var f in now.Ferries)
        {
            if (Target(f) is not { } target) { _shown.Remove(f.Id); continue; }
            // New, started over, or not animated: straight to the real position. Otherwise Step eases toward it.
            if (!Animate || !_shown.TryGetValue(f.Id, out var at) || at > target) _shown[f.Id] = target;
        }
    }

    private static double? Target(MapFerry f) => f.Progress is { } p && !double.IsNaN(p) ? Math.Clamp(p, 0, 1) : null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window != null) _window.PropertyChanged += OnWindowChanged;
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window != null) _window.PropertyChanged -= OnWindowChanged;
        _window = null;
        StopTimer();
        _land?.Dispose();
        _land = null;
    }

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty) UpdateTimer();
    }

    private bool NeedsFrames => Animate && TopLevel.GetTopLevel(this) != null && IsEffectivelyVisible
        && _window is not { WindowState: WindowState.Minimized } && (Scene.Ferries.Count > 0 || _rings.Count > 0);

    private void UpdateTimer()
    {
        if (!NeedsFrames)
        {
            StopTimer();
            return;
        }
        var interval = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(FrameRate, 1, 60));
        if (_timer != null)
        {
            _timer.Interval = interval;
            return;
        }
        _lastTick = Environment.TickCount64;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private void StopTimer()
    {
        if (_timer == null) return;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = Environment.TickCount64;
        Step(TimeSpan.FromMilliseconds(Math.Min(now - _lastTick, 200)));
        _lastTick = now;
    }

    /// <summary>One frame: ferries ease toward their reported position, rings grow, then a redraw.</summary>
    internal void Step(TimeSpan passed)
    {
        var dt = passed.TotalSeconds;
        _clock += dt;
        foreach (var f in Scene.Ferries)
            if (Target(f) is { } target && _shown.TryGetValue(f.Id, out var at))
                _shown[f.Id] = Math.Min(target, at + (target - at) * Math.Min(1, dt * EasePerSecond));
        for (var i = _rings.Count - 1; i >= 0; i--)
        {
            _rings[i] = (_rings[i].At, _rings[i].Age + dt);
            if (_rings[i].Age >= RingSeconds) _rings.RemoveAt(i);
        }
        InvalidateVisual();
        UpdateTimer(); // a page hidden further up the tree has no event of its own
    }

    public override void Render(DrawingContext ctx)
    {
        if (Bounds.Width < 2 || Bounds.Height < 2) return;
        if (_timer == null && NeedsFrames) Dispatcher.UIThread.Post(UpdateTimer); // shown again
        var size = Bounds.Size;
        EnsureLand(size);
        ctx.DrawImage(_land!, new Rect(_land!.Size), new Rect(size));

        var view = View;
        Point P(MapPoint m) => new(m.X * view.Scale + view.OffsetX, m.Y * view.Scale + view.OffsetY);
        var k = Math.Clamp(view.Scale, 0.55, 1.25); // ships and dots stay readable on a phone
        var ports = new Dictionary<Guid, MapPort>();
        foreach (var p in Scene.Ports) ports[p.Id] = p;
        var taken = new List<Rect>();

        var routePen = new Pen(Brush("Route"), 1.5 * k, new DashStyle([1.5, 5], 0), PenLineCap.Round);
        foreach (var (a, b) in Scene.Ports.Where(p => p is { IsOnline: true, IsThisDevice: false })
                     .Select(p => (Guid.Empty, p.Id)).Concat(Scene.Ferries.Select(f => (f.From, f.To)))
                     .Select(r => r.Item1.CompareTo(r.Item2) <= 0 ? r : (r.Item2, r.Item1)).Distinct())
            if (ports.TryGetValue(a, out var from) && ports.TryGetValue(b, out var to))
                ctx.DrawGeometry(null, routePen, Curve(P(from.At), P(MapLayout.Control(from.At, to.At)), P(to.At)));

        foreach (var (at, age) in _rings)
            using (ctx.PushOpacity(1 - age / RingSeconds))
                ctx.DrawEllipse(null, new Pen(Brush("LandEdge"), 3 * k), P(at), (8 + 34 * age / RingSeconds) * k, (8 + 34 * age / RingSeconds) * k);

        if (Backdrop == null)
            foreach (var place in MapLayout.Places)
            {
                if ((!ShowNames && !place.IsGold) || Scene.Ports.Any(p => p.Place == place.Name)) continue;
                var text = Text(place.Name, place.IsGold ? 15 : 12.5, place.IsGold ? "Gold" : "Text", place.IsGold);
                taken.Add(DrawText(ctx, text, PlaceOrigin(place, view, text.Width, text.Height), size));
            }

        foreach (var p in Scene.Ports)
        {
            var c = P(p.At);
            ctx.DrawEllipse(Brush("Halo"), null, c, 8 * k, 8 * k);
            ctx.DrawEllipse(Brush(p.IsOnline || p.IsThisDevice ? "Port" : "PortOff"), null, c, 5 * k, 5 * k);
            taken.Add(new Rect(c.X - 8 * k, c.Y - 8 * k, 16 * k, 16 * k));
            if (!ShowNames && !p.IsGold) continue;
            var name = p.Place.Length > 0 ? p.Place : p.Name.Length > 20 ? p.Name[..19] + "…" : p.Name;
            var text = Text(name, p.IsGold ? 15 : 12.5, p.IsGold ? "Gold" : "Text", p.IsGold);
            var left = p.At.X < 400; // the peninsula's names go inland to the left, Borneo's inland below
            var origin = left ? new Point(c.X - text.Width - 12 * k, c.Y - text.Height / 2) : new Point(c.X - text.Width / 2, c.Y + 10 * k);
            taken.Add(DrawText(ctx, text, origin, size));
        }

        var ships = new List<(MapFerry Ferry, Point At, double Turn, int Dir, FormattedText Label)>();
        foreach (var f in Scene.Ferries)
        {
            if (!ports.TryGetValue(f.From, out var from) || !ports.TryGetValue(f.To, out var to) || from == to) continue;
            // The line runs from port to port, so 0 % and 100 % are the ports themselves.
            var t = _shown.TryGetValue(f.Id, out var s) ? s : 0.5;
            var at = P(MapLayout.At(from.At, to.At, t));
            var bob = Animate ? Math.Sin(_clock * 1.9 + (f.Id.GetHashCode() & 7)) : 0;
            var name = f.Label.Length > 28 ? f.Label[..13] + "…" + f.Label[^13..] : f.Label;
            var label = Text(f.Progress == null || double.IsNaN(f.Progress.Value) ? name : $"{name}  {Math.Floor(Math.Clamp(f.Progress.Value, 0, 1) * 100):0}%", 12, "Text", true);
            ships.Add((f, at + new Vector(0, bob * 1.6 * k), bob * 0.03, to.At.X >= from.At.X ? 1 : -1, label));
        }
        foreach (var s in ships)
        {
            DrawShip(ctx, s.At, s.Turn, s.Dir, 0.42 * k);
            taken.Add(new Rect(s.At.X - 28 * k, s.At.Y - 22 * k, 56 * k, 28 * k));
        }
        var spots = ships.Select(s => (Keep(new Rect(s.At.X - s.Label.Width / 2, s.At.Y - 24 * k - s.Label.Height, s.Label.Width, s.Label.Height), size),
            Keep(new Rect(s.At.X - s.Label.Width / 2, s.At.Y + 9 * k, s.Label.Width, s.Label.Height), size))).ToList();
        var labels = ships.Select(s => s.Label).ToList();
        foreach (var m in Scene.More)
        {
            if (!ports.TryGetValue(m.From, out var from) || !ports.TryGetValue(m.To, out var to)) continue;
            var text = Text($"+{m.Count} more", 12, "Text", true);
            var c = P(MapLayout.At(from.At, to.At, 0.12));
            labels.Add(text);
            spots.Add((Keep(new Rect(c.X + 10 * k, c.Y + 8 * k, text.Width, text.Height), size),
                Keep(new Rect(c.X + 10 * k, c.Y - 8 * k - text.Height, text.Width, text.Height), size)));
        }
        var places = PlaceLabels(spots, taken);
        for (var i = 0; i < labels.Count; i++)
            if (places[i] >= 0) DrawText(ctx, labels[i], (places[i] == 0 ? spots[i].Item1 : spots[i].Item2).Position, size);
    }

    private static Point PlaceOrigin(PlaceName place, MapView view, double width, double height)
    {
        double x = place.At.X * view.Scale + view.OffsetX, y = place.At.Y * view.Scale + view.OffsetY, gap = 8 * view.Scale;
        return new(x + place.DirX * (gap + width / 2) - width / 2, y + place.DirY * (gap + height / 2) - height / 2);
    }

    /// <summary>About where a place's name is, for keeping cards off it.</summary>
    internal static Rect PlaceBox(PlaceName place, MapView view)
    {
        double width = place.Name.Length * (place.IsGold ? 9 : 7), height = place.IsGold ? 20 : 17;
        var at = PlaceOrigin(place, view, width, height);
        return new Rect(Math.Max(4, at.X), Math.Max(2, at.Y), width, height); // drawn text is kept inside the map the same way
    }

    /// <summary>For each ferry name: 0 = above the ferry, 1 = below it, -1 = no room (its row still names it).</summary>
    internal static int[] PlaceLabels(IReadOnlyList<(Rect Above, Rect Below)> labels, IReadOnlyList<Rect> taken)
    {
        var used = taken.ToList();
        var result = new int[labels.Count];
        for (var i = 0; i < labels.Count; i++)
        {
            var (above, below) = labels[i];
            result[i] = !used.Any(u => u.Intersects(above)) ? 0 : !used.Any(u => u.Intersects(below)) ? 1 : -1;
            if (result[i] >= 0) used.Add(result[i] == 0 ? above : below);
        }
        return result;
    }

    private static Rect Keep(Rect r, Size size) =>
        r.WithX(Math.Max(4, Math.Min(r.X, size.Width - r.Width - 4))).WithY(Math.Max(2, Math.Min(r.Y, size.Height - r.Height - 2)));

    private Rect DrawText(DrawingContext ctx, FormattedText text, Point at, Size size)
    {
        var box = Keep(new Rect(at, new Size(text.Width, text.Height)), size);
        if (text.BuildGeometry(box.Position) is { } outline) ctx.DrawGeometry(null, new Pen(Brush("Halo"), 4, lineJoin: PenLineJoin.Round), outline);
        ctx.DrawText(text, box.Position);
        return box;
    }

    private FormattedText Text(string text, double size, string colour, bool bold = false, FontStyle style = FontStyle.Normal) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(this.TryFindResource("Ferry.UiFont", out var f) && f is FontFamily font ? font : FontFamily.Default, style,
                bold ? FontWeight.SemiBold : FontWeight.Normal), size, Brush(colour));

    private IBrush Brush(string name) =>
        this.TryFindResource("Ferry.Map." + name, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;

    private static StreamGeometry Curve(Point a, Point c, Point b)
    {
        var g = new StreamGeometry();
        using var s = g.Open();
        s.BeginFigure(a, false);
        s.QuadraticBezierTo(c, b);
        s.EndFigure(false);
        return g;
    }

    private static readonly Geometry Hull = Geometry.Parse("M-62,-16 L68,-18 Q60,4 48,10 L-54,10 Z");
    private static readonly Geometry Cabin = Geometry.Parse("M-48,-18 L-44,-34 L30,-34 L42,-18 Z M-34,-36 L-30,-48 L10,-48 L18,-36 Z M-20,-50 L-18,-62 L-6,-62 L-6,-50 Z");

    private void DrawShip(DrawingContext ctx, Point at, double turn, int dir, double scale)
    {
        using var _ = ctx.PushTransform(Matrix.CreateScale(scale * dir, scale) * Matrix.CreateRotation(turn) * Matrix.CreateTranslation(at.X, at.Y));
        var edge = new Pen(Brush("Halo"), 5, lineJoin: PenLineJoin.Round);
        ctx.DrawGeometry(Brush("Ferry"), edge, Hull);
        ctx.DrawGeometry(Brush("Ferry"), edge, Cabin);
        ctx.DrawGeometry(Brush("Ferry"), null, Hull);
        ctx.DrawRectangle(Brush("FerryBand"), null, new Rect(-58, -8, 116, 6));
        for (var x = -36; x <= 24; x += 12) ctx.DrawRectangle(Brush("FerryBand"), null, new Rect(x, -30, 6, 6));
    }

    private void EnsureLand(Size size)
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var pixels = PixelSize.FromSize(size, scaling);
        var key = (pixels, (object)ActualThemeVariant, Backdrop, FitWidthMode, ShowNames);
        if (_land != null && _landKey == key) return;
        _land?.Dispose();
        // In plain pixels with our own scale: a bitmap with a higher DPI is drawn enlarged on a scaled display.
        _land = new RenderTargetBitmap(pixels, new Vector(96, 96));
        _landKey = key;
        LandBuilds++;
        using var ctx = _land.CreateDrawingContext();
        using (ctx.PushTransform(Matrix.CreateScale(pixels.Width / size.Width, pixels.Height / size.Height))) DrawLand(ctx, size);
    }

    private void DrawLand(DrawingContext ctx, Size size)
    {
        var all = new Rect(size);
        ctx.DrawRectangle(Brush("Sea1"), null, all);
        if (Backdrop is { } picture)
        {
            // Over the same area as Malaysia, so a port stays on its spot in the picture at every window size.
            var over = View;
            var scale = Math.Max(MapLayout.Width / picture.Size.Width, MapLayout.Height / picture.Size.Height);
            var (w, h) = (MapLayout.Width / scale, MapLayout.Height / scale);
            var on = new Rect(over.OffsetX, over.OffsetY, MapLayout.Width * over.Scale, MapLayout.Height * over.Scale);
            using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                ctx.DrawImage(picture, new Rect((picture.Size.Width - w) / 2, (picture.Size.Height - h) / 2, w, h), on);
            ctx.DrawRectangle(Brush("Shade"), null, on);
            return;
        }
        var view = View;
        var (malaysia, neighbours) = Coast.Value;
        using (ctx.PushTransform(Matrix.CreateScale(view.Scale, view.Scale) * Matrix.CreateTranslation(view.OffsetX, view.OffsetY)))
        {
            // Shallow water around the coasts, in three soft steps.
            foreach (var (width, opacity) in new[] { (64.0, 0.35), (40.0, 0.5), (20.0, 0.8) })
                using (ctx.PushOpacity(opacity))
                {
                    var pen = new Pen(Brush("Sea2"), width, lineJoin: PenLineJoin.Round);
                    ctx.DrawGeometry(null, pen, neighbours);
                    ctx.DrawGeometry(null, pen, malaysia);
                }
            var wave = new Pen(Brush("Wave"), 1.3, lineCap: PenLineCap.Round);
            for (var row = 0; row < 14; row++)
                for (var i = 0; i < 9; i++)
                {
                    double x = (i * 137 + row * 71) % 1160 - 50, y = 40 + row * 42;
                    var g = new StreamGeometry();
                    using (var s = g.Open())
                    {
                        s.BeginFigure(new Point(x, y), false);
                        s.QuadraticBezierTo(new Point(x + 8, y - 5), new Point(x + 16, y));
                        s.QuadraticBezierTo(new Point(x + 24, y + 5), new Point(x + 32, y));
                        s.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, wave, g);
                }
            ctx.DrawGeometry(Brush("Neighbour"), new Pen(Brush("NeighbourEdge"), 1), neighbours);
            using (ctx.PushOpacity(0.18)) ctx.DrawGeometry(null, new Pen(Brush("LandEdge"), 10, lineJoin: PenLineJoin.Round), malaysia);
            ctx.DrawGeometry(Brush("Land"), new Pen(Brush("LandEdge"), 1.5, lineJoin: PenLineJoin.Round), malaysia);
            DrawTowers(ctx, new Point(146, 344));
            DrawPeak(ctx, new Point(893, 212));
        }
        if (view.OffsetY > 1 && Brush("Sea1") is ISolidColorBrush sea)
        {
            // The control is higher than the map: its top and bottom edge melt into the sea.
            var clear = Color.FromArgb(0, sea.Color.R, sea.Color.G, sea.Color.B);
            var fade = MapLayout.Height * view.Scale * 0.14;
            void Fade(double from, double to) => ctx.DrawRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, from, RelativeUnit.Absolute), EndPoint = new RelativePoint(0, to, RelativeUnit.Absolute),
                GradientStops = [new GradientStop(sea.Color, 0), new GradientStop(clear, 1)],
            }, null, all);
            Fade(view.OffsetY - 32 * view.Scale, view.OffsetY + fade);
            Fade(size.Height - view.OffsetY + 32 * view.Scale, size.Height - view.OffsetY - fade);
        }
        if (!ShowNames) return;
        void Name(string text, double x, double y, double fontSize, string colour, bool bold, FontStyle style = FontStyle.Normal)
        {
            var t = Text(text, fontSize, colour, bold, style);
            ctx.DrawText(t, new Point(x * view.Scale + view.OffsetX - t.Width / 2, y * view.Scale + view.OffsetY - t.Height / 2));
        }
        Name("Laut China Selatan", 470, 200, 15, "SeaText", false, FontStyle.Italic);
        Name("SARAWAK", 690, 402, 12, "Mark", true);
        Name("SABAH", 935, 262, 12, "Mark", true);
    }

    /// <summary>KLCC.</summary>
    private void DrawTowers(DrawingContext ctx, Point at)
    {
        foreach (var d in new[] { -6, 6 })
            ctx.DrawGeometry(Brush("Mark"), null, Geometry.Parse(FormattableString.Invariant(
                $"M{at.X + d - 3.6},{at.Y} v-17 l1.6,-7 l2,-10 l2,10 l1.6,7 v17 Z")));
        ctx.DrawRectangle(Brush("Mark"), null, new Rect(at.X - 4, at.Y - 15, 8, 2.4));
    }

    /// <summary>Gunung Kinabalu.</summary>
    private void DrawPeak(DrawingContext ctx, Point at)
    {
        ctx.DrawGeometry(Brush("FerryBand"), null, Geometry.Parse(FormattableString.Invariant($"M{at.X - 17},{at.Y} l11,-17 l4,4 l5,-7 l5,7 l10,13 Z")));
        ctx.DrawGeometry(Brush("Ferry"), null, Geometry.Parse(FormattableString.Invariant($"M{at.X - 1},{at.Y - 14.5} l4,-5.5 l3.5,5 l-3.5,2 Z")));
    }
}
