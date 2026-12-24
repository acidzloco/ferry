using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Ferry.Themes;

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
    public static readonly StyledProperty<bool> ShowIdleFerryProperty =
        AvaloniaProperty.Register<FerryMapControl, bool>(nameof(ShowIdleFerry));
    public static readonly StyledProperty<LoadedFleetTheme?> FleetThemeProperty =
        AvaloniaProperty.Register<FerryMapControl, LoadedFleetTheme?>(nameof(FleetTheme));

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
        AffectsRender<FerryMapControl>(SceneProperty, BackdropProperty, FitWidthModeProperty, ShowNamesProperty, ShowIdleFerryProperty, FleetThemeProperty);
    }

    public FerryMapControl()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        EffectiveViewportChanged += (_, _) => UpdateTimer();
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
    /// <summary>When true and no transfer is running, show an anchored ferry bobbing on the waves (or sailing to a connected port).</summary>
    public bool ShowIdleFerry { get => GetValue(ShowIdleFerryProperty); set => SetValue(ShowIdleFerryProperty, value); }
    /// <summary>Active fleet theme pack (defaults to the Borneo Fleet theme).</summary>
    public LoadedFleetTheme? FleetTheme { get => GetValue(FleetThemeProperty); set => SetValue(FleetThemeProperty, value); }

    private LoadedFleetTheme ActiveTheme => FleetTheme ?? FleetThemeLoader.Default;
    private bool EffectiveAnimate => Animate && !(ActiveTheme.Manifest.Accessibility?.ReducedMotion ?? false);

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
            || change.Property == FrameRateProperty || change.Property == ShowIdleFerryProperty || change.Property == FleetThemeProperty) UpdateTimer();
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

    private bool NeedsFrames => EffectiveAnimate && TopLevel.GetTopLevel(this) != null && IsEffectivelyVisible
        && _window is not { WindowState: WindowState.Minimized }
        && (Scene.Ferries.Count > 0 || _rings.Count > 0 || (ShowIdleFerry && Scene.Ports.Any(p => p.IsThisDevice)));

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
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = interval };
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

        var seaLanes = Backdrop == null;
        var routePen = new Pen(Brush("Route"), 1.5 * k, new DashStyle([1.5, 5], 0), PenLineCap.Round);
        foreach (var (a, b) in Scene.Ports.Where(p => p is { IsOnline: true, IsThisDevice: false })
                     .Select(p => (Guid.Empty, p.Id)).Concat(Scene.Ferries.Select(f => (f.From, f.To)))
                     .Select(r => r.Item1.CompareTo(r.Item2) <= 0 ? r : (r.Item2, r.Item1)).Distinct())
            if (ports.TryGetValue(a, out var from) && ports.TryGetValue(b, out var to))
                ctx.DrawGeometry(null, routePen, RouteGeometry(MapLayout.RoutePoints(from.At, to.At, seaLanes), P));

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

        var ships = new List<(MapFerry Ferry, Point At, double Turn, int Dir, FormattedText Label, string? ShipId, string DeviceKind)>();
        foreach (var f in Scene.Ferries)
        {
            if (!ports.TryGetValue(f.From, out var from) || !ports.TryGetValue(f.To, out var to) || from == to) continue;
            // The line runs from port to port, so 0 % and 100 % are the ports themselves.
            var t = _shown.TryGetValue(f.Id, out var s) ? s : 0.5;
            var at = P(MapLayout.At(from.At, to.At, t, seaLanes));
            var (dir, angle) = MapLayout.Heading(from.At, to.At, t, goingForward: true, seaLanes: seaLanes);
            var bob = EffectiveAnimate ? Math.Sin(_clock * 1.9 + (f.Id.GetHashCode() & 7)) : 0;
            var name = f.Label.Length > 28 ? f.Label[..13] + "…" + f.Label[^13..] : f.Label;
            var label = Text(f.Progress == null || double.IsNaN(f.Progress.Value) ? name : $"{name}  {Math.Floor(Math.Clamp(f.Progress.Value, 0, 1) * 100):0}%", 12, "Text", true);
            var peer = to.IsThisDevice ? from : to;
            ships.Add((f, at + new Vector(0, bob * 1.6 * k), angle + bob * 0.03, dir, label, f.ShipId ?? peer.ShipId, DeviceKindOf(peer.Look)));
        }
        foreach (var s in ships)
        {
            DrawFleetShip(ctx, s.ShipId, s.DeviceKind, s.At, s.Turn, s.Dir, 1.0 * k);
            taken.Add(new Rect(s.At.X - 28 * k, s.At.Y - 22 * k, 56 * k, 28 * k));
        }
        if (ShowIdleFerry && ships.Count == 0 && Scene.Ports.FirstOrDefault(p => p.IsThisDevice) is { } home)
        {
            var others = Scene.Ports.Where(p => !p.IsThisDevice).ToList();
            if (others.Count == 0)
            {
                DrawCannonShip(ctx, home.At, null, home.ShipId, DeviceKindOf(home.Look), 0, k);
            }
            else
            {
                // Draw the flagship ("induk", e.g. Soviet Carrier) off the home port; offline cannons launch from it!
                var indukDir = home.At.X < 400 ? 1 : -1;
                var indukBob = EffectiveAnimate ? Math.Sin(_clock * 1.5) : 0;
                var indukAnchor = new MapPoint(home.At.X + 30 * indukDir, home.At.Y + 6);
                var indukPt = P(indukAnchor) + new Vector(0, indukBob * 1.6 * k);
                DrawFleetShip(ctx, home.ShipId, DeviceKindOf(home.Look), indukPt, indukBob * 0.03, indukDir, 1.05 * k);
                taken.Add(new Rect(indukPt.X - 32 * k, indukPt.Y - 24 * k, 64 * k, 32 * k));

                var onlineCount = others.Count(p => p.IsOnline);
                var onlineIdx = 0;
                var offlineIdx = 0;
                var step = Math.PI * 2.0 / Math.Max(2, onlineCount);
                foreach (var target in others)
                {
                    if (target.IsOnline)
                    {
                        var phase = _clock * 0.65 + onlineIdx * step;
                        var t = EffectiveAnimate ? 0.5 - 0.5 * Math.Cos(phase) : 0.5;
                        var goingOut = !EffectiveAnimate || Math.Sin(phase) >= 0;
                        var bob = EffectiveAnimate ? Math.Sin(_clock * 2.1 + onlineIdx * 1.3) : 0;
                        var at = P(MapLayout.At(home.At, target.At, t, seaLanes)) + new Vector(0, bob * 2.0 * k);
                        var (dir, angle) = MapLayout.Heading(home.At, target.At, t, goingForward: goingOut, seaLanes: seaLanes);
                        DrawFleetShip(ctx, target.ShipId, DeviceKindOf(target.Look), at, angle + bob * 0.04, dir, 0.92 * k);
                        taken.Add(new Rect(at.X - 28 * k, at.Y - 22 * k, 56 * k, 28 * k));
                        onlineIdx++;
                    }
                    else
                    {
                        DrawCannonShip(ctx, target.At, indukPt, target.ShipId, DeviceKindOf(target.Look), offlineIdx, k);
                        offlineIdx++;
                    }
                }
            }
        }
        var spots = ships.Select(s => (Keep(new Rect(s.At.X - s.Label.Width / 2, s.At.Y - 24 * k - s.Label.Height, s.Label.Width, s.Label.Height), size),
            Keep(new Rect(s.At.X - s.Label.Width / 2, s.At.Y + 9 * k, s.Label.Width, s.Label.Height), size))).ToList();
        var labels = ships.Select(s => s.Label).ToList();
        foreach (var m in Scene.More)
        {
            if (!ports.TryGetValue(m.From, out var from) || !ports.TryGetValue(m.To, out var to)) continue;
            var text = Text($"+{m.Count} more", 12, "Text", true);
            var c = P(MapLayout.At(from.At, to.At, 0.12, seaLanes));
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

    private static StreamGeometry RouteGeometry(IReadOnlyList<MapPoint> points, Func<MapPoint, Point> project)
    {
        var g = new StreamGeometry();
        if (points.Count < 2) return g;
        using var s = g.Open();
        s.BeginFigure(project(points[0]), false);
        for (var i = 1; i < points.Count; i++) s.LineTo(project(points[i]));
        s.EndFigure(false);
        return g;
    }

    private static readonly Geometry PirateHull = Geometry.Parse("M-60,-28 L-42,-28 L-36,-14 L42,-14 L58,-22 L76,-28 L56,-8 Q48,8 38,10 L-48,10 Q-58,4 -60,-28 Z");
    private static readonly Geometry PirateSailMain = Geometry.Parse("M-6,-22 Q10,-46 -4,-72 L20,-70 Q32,-46 18,-22 Z");
    private static readonly Geometry PirateSailFore = Geometry.Parse("M26,-20 Q38,-38 28,-58 L46,-56 Q56,-38 44,-20 Z");
    private static readonly IBrush WoodHull = new SolidColorBrush(Color.Parse("#7A4528"));
    private static readonly IBrush WoodTrim = new SolidColorBrush(Color.Parse("#A96B42"));
    private static readonly IBrush SailCream = new SolidColorBrush(Color.Parse("#F7F1E5"));
    private static readonly IBrush SmokeBrush = new SolidColorBrush(Color.FromArgb(140, 180, 180, 180));
    private static readonly IBrush BoomBrush = new SolidColorBrush(Color.FromArgb(200, 255, 140, 0));
    private static readonly Pen DarkEdgePen = new(new SolidColorBrush(Color.Parse("#3A1E10")), 1.6, lineJoin: PenLineJoin.Round);
    private static readonly Pen MastPen = new(new SolidColorBrush(Color.Parse("#4A2A18")), 3.2, lineCap: PenLineCap.Round);
    private static readonly Pen WhiteFlagEdge = new(Brushes.White, 1.2);
    private static readonly Pen WhiteCrossPen = new(Brushes.White, 1.5, lineCap: PenLineCap.Round);
    private static readonly Pen CannonBarrelPen = new(new SolidColorBrush(Color.Parse("#2B2B2B")), 6, lineCap: PenLineCap.Round);
    private static readonly Pen CannonWheelPen = new(Brushes.Black, 1);

    private void DrawShip(DrawingContext ctx, Point at, double turn, int dir, double scale, bool pirateFlag = false, double opacity = 1.0)
    {
        using var op = opacity < 0.99 ? ctx.PushOpacity(opacity) : default;
        using var _ = ctx.PushTransform(Matrix.CreateScale(scale * dir, scale) * Matrix.CreateRotation(turn) * Matrix.CreateTranslation(at.X, at.Y));
        var edge = new Pen(Brush("Halo"), 5, lineJoin: PenLineJoin.Round);

        // Halo outline
        ctx.DrawGeometry(WoodHull, edge, PirateHull);
        // Masts
        ctx.DrawLine(MastPen, new Point(6, -14), new Point(6, -96));
        ctx.DrawLine(MastPen, new Point(34, -14), new Point(34, -68));

        // Billowing sails
        ctx.DrawGeometry(SailCream, DarkEdgePen, PirateSailMain);
        ctx.DrawGeometry(SailCream, DarkEdgePen, PirateSailFore);

        // Wooden hull + trim + cannon ports
        ctx.DrawGeometry(WoodHull, DarkEdgePen, PirateHull);
        ctx.DrawRectangle(WoodTrim, null, new Rect(-46, -6, 82, 4));
        for (var x = -32; x <= 24; x += 14)
            ctx.DrawEllipse(Brushes.Black, null, new Point(x, 1), 2.3, 2.3);

        if (pirateFlag)
        {
            // Waving Jolly Roger pirate flag on the main mast!
            var wave = Animate ? Math.Sin(_clock * 6.5) * 2.8 : 0;
            var flag = new StreamGeometry();
            using (var s = flag.Open())
            {
                s.BeginFigure(new Point(6, -95), true);
                s.QuadraticBezierTo(new Point(-10, -98 + wave), new Point(-26, -94 - wave));
                s.LineTo(new Point(-26, -74 - wave));
                s.QuadraticBezierTo(new Point(-10, -78 + wave), new Point(6, -75));
                s.EndFigure(true);
            }
            ctx.DrawGeometry(Brushes.Black, WhiteFlagEdge, flag);
            ctx.DrawEllipse(Brushes.White, null, new Point(-10, -86), 4.2, 3.8);
            ctx.DrawLine(WhiteCrossPen, new Point(-16, -79), new Point(-4, -83));
            ctx.DrawLine(WhiteCrossPen, new Point(-16, -83), new Point(-4, -79));
        }
    }

    private static string DeviceKindOf(DeviceLook look) => look switch
    {
        DeviceLook.Pc => "desktop",
        DeviceLook.Phone => "phone",
        DeviceLook.Ps5 => "ps5",
        _ => "other",
    };

    private void DrawFleetShip(DrawingContext ctx, string? shipId, string deviceKind, Point at, double turn, int dir, double scale, double opacity = 1.0)
    {
        if (ShipSprites.Draw(ctx, ActiveTheme, shipId, deviceKind, at, turn, dir, scale, Brush("Halo"), opacity))
            return;
        DrawShip(ctx, at, turn, dir, 0.42 * scale, pirateFlag: shipId == "pirate_ship", opacity: opacity);
    }

    private void DrawCannonShip(DrawingContext ctx, MapPoint portAt, Point? indukAt, string? shipId, string deviceKind, int index, double k)
    {
        var view = View;
        Point P(MapPoint m) => new(m.X * view.Scale + view.OffsetX, m.Y * view.Scale + view.OffsetY);
        var anim = EffectiveAnimate;
        var angle = anim ? _clock * 0.8 + index * 1.7 : 0;
        var driftX = Math.Cos(angle) * 22;
        var driftY = Math.Sin(angle) * 10;
        var anchor = new MapPoint(portAt.X + (portAt.X < 400 ? 28 : -28) + driftX, portAt.Y + 14 + driftY);
        var basePt = P(anchor);
        var bob = anim ? Math.Sin(_clock * 2.1 + index) : 0;
        var dir = !anim || -Math.Sin(angle) >= 0 ? 1 : -1;

        // 4.8s long-range artillery cycle from the flagship ("induk"):
        // 0..0.52 high-arc cannonball across the sea, 0.52..0.72 boom + splash, 0.55..0.90 sinking, 0.90..1.0 resurface
        var cycle = anim ? ((_clock + index * 1.45) % 4.8) / 4.8 : 0.1;
        double sinkY = 0, tilt = bob * 0.09, opacity = 1.0;
        if (cycle >= 0.55 && cycle < 0.90)
        {
            var s = (cycle - 0.55) / 0.35;
            var sinkCurve = Math.Sin(s * Math.PI);
            sinkY = sinkCurve * 14 * k;
            tilt += sinkCurve * 0.42 * dir;
            opacity = 1.0 - sinkCurve * 0.45;
        }
        var shipAt = basePt + new Vector(0, bob * 2.2 * k + sinkY);
        DrawFleetShip(ctx, shipId, deviceKind, shipAt, tilt, dir, 0.92 * k, opacity: opacity);

        if (!anim) return;

        // Launch point: the flagship ("induk") bow across the sea! Falls back to local shore cannon if no other peers exist.
        Point muzzle;
        if (indukAt is { } carrier)
        {
            var aimDir = shipAt.X >= carrier.X ? 1 : -1;
            muzzle = carrier + new Vector(18 * k * aimDir, -6 * k);
        }
        else
        {
            var cannonAt = basePt + new Vector(-58 * k * dir, -34 * k);
            using (ctx.PushTransform(Matrix.CreateScale(k * dir, k) * Matrix.CreateTranslation(cannonAt.X, cannonAt.Y)))
            {
                ctx.DrawLine(CannonBarrelPen, new Point(-6, 0), new Point(9, -5));
                ctx.DrawEllipse(WoodHull, CannonWheelPen, new Point(-2, 4), 5, 5);
            }
            muzzle = cannonAt + new Vector(9 * k * dir, -5 * k);
        }

        if (cycle < 0.14)
        {
            // Big muzzle flash + firing smoke right off the induk!
            var f = 1.0 - cycle / 0.14;
            using (ctx.PushOpacity(f))
            {
                ctx.DrawEllipse(SmokeBrush, null, muzzle + new Vector(0, -4 * k), (10 + 10 * (1 - f)) * k, (7 + 7 * (1 - f)) * k);
                ctx.DrawEllipse(Brushes.Orange, new Pen(Brushes.Yellow, 1.8 * k), muzzle, 9 * k, 6.5 * k);
            }
        }

        if (cycle < 0.52)
        {
            // Long-range parabolic cannonball soaring across the sea with fading smoke trail!
            var u = cycle / 0.52;
            var dist = double.Hypot(shipAt.X - muzzle.X, shipAt.Y - muzzle.Y);
            var arc = Math.Clamp(dist * 0.30, 38 * k, 155 * k);
            Point ArcPoint(double t) => new(
                muzzle.X + (shipAt.X - muzzle.X) * t,
                muzzle.Y + (shipAt.Y - 6 * k - muzzle.Y) * t - Math.Sin(t * Math.PI) * arc);

            // Fading artillery smoke trail behind the cannonball
            foreach (var (lag, rad, alpha) in new[] { (0.14, 2.2, 0.35), (0.09, 3.0, 0.55), (0.045, 3.8, 0.78) })
            {
                var tu = u - lag;
                if (tu <= 0) continue;
                using (ctx.PushOpacity(alpha))
                    ctx.DrawEllipse(SmokeBrush, null, ArcPoint(tu), rad * k, rad * k);
            }
            var ball = ArcPoint(u);
            ctx.DrawEllipse(Brushes.Black, new Pen(Brushes.OrangeRed, 1.5 * k), ball, 4.6 * k, 4.6 * k);
        }
        else if (cycle < 0.72)
        {
            // Boom starburst + water splash ring on the offline ship!
            var b = (cycle - 0.52) / 0.20;
            using (ctx.PushOpacity(1.0 - b))
            {
                var r = (7 + 20 * b) * k;
                ctx.DrawEllipse(BoomBrush, new Pen(Brushes.OrangeRed, 2.2 * k), shipAt + new Vector(0, -6 * k), r, r * 0.75);
                ctx.DrawEllipse(Brushes.Yellow, null, shipAt + new Vector(0, -6 * k), r * 0.45, r * 0.45);
                ctx.DrawEllipse(null, new Pen(Brushes.White, 2.2 * k), basePt + new Vector(0, 6 * k), (8 + 22 * b) * k, (4 + 9 * b) * k);
            }
        }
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
