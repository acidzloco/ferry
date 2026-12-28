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

        if (Scene.Ports.FirstOrDefault(p => p.IsThisDevice) is { } mine)
        {
            var terminal = TerminalBox(mine.At);
            MapPlaces.DrawTerminal(ctx, terminal, k, _clock, EffectiveAnimate);
            taken.Add(terminal);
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
            DrawFleetShip(ctx, s.ShipId, s.DeviceKind, s.At, s.Turn, s.Dir, 1.0 * k, sailing: true);
            taken.Add(ShipBox(s.ShipId, s.DeviceKind, s.At, 1.0 * k));
        }
        if (ShowIdleFerry && ships.Count == 0 && Scene.Ports.FirstOrDefault(p => p.IsThisDevice) is { } home)
        {
            var others = Scene.Ports.Where(p => !p.IsThisDevice).ToList();
            if (others.Count == 0)
            {
                DrawCannonShip(ctx, home.At, null, home.ShipId, DeviceKindOf(home.Look), 0, k, atHome: true);
            }
            else
            {
                // Draw the flagship ("induk", e.g. Soviet Carrier) off the home port; offline cannons launch from it!
                var indukDir = MapPlaces.SeaSide(home.At);
                var indukBob = EffectiveAnimate ? Math.Sin(_clock * 1.5) : 0;
                var indukPt = P(home.At) + new Vector(MapPlaces.Berth(k) * indukDir, (12 + indukBob * 1.6) * k); // berthed at the end of the terminal
                DrawFleetShip(ctx, home.ShipId, DeviceKindOf(home.Look), indukPt, indukBob * 0.03, indukDir, 1.05 * k);
                taken.Add(ShipBox(home.ShipId, DeviceKindOf(home.Look), indukPt, 1.05 * k));
                var gun = ShipSprites.Muzzle(ActiveTheme, home.ShipId, DeviceKindOf(home.Look), 1.05 * k);
                var muzzle = indukPt + new Vector(gun.X * indukDir, gun.Y);

                var onlineCount = others.Count(p => p.IsOnline);
                var onlineIdx = 0;
                var offlineIdx = 0;
                var step = Math.PI * 2.0 / Math.Max(2, onlineCount);
                foreach (var target in others)
                {
                    if (target.IsOnline)
                    {
                        var phase = _clock * 0.65 + onlineIdx * step;
                        // It turns round before it reaches the flagship at the end of the terminal.
                        var length = Math.Sqrt(Math.Pow(target.At.X - home.At.X, 2) + Math.Pow(target.At.Y - home.At.Y, 2)) * view.Scale;
                        var near = Math.Clamp((MapPlaces.Berth(k) + 135 * k) / Math.Max(1, length), 0.17, 0.7);
                        var t = EffectiveAnimate ? (near + 0.93) / 2 - (0.93 - near) / 2 * Math.Cos(phase) : Math.Max(0.5, near);
                        var goingOut = !EffectiveAnimate || Math.Sin(phase) >= 0;
                        var bob = EffectiveAnimate ? Math.Sin(_clock * 2.1 + onlineIdx * 1.3) : 0;
                        var at = P(MapLayout.At(home.At, target.At, t, seaLanes)) + new Vector(0, bob * 2.0 * k);
                        var (dir, angle) = MapLayout.Heading(home.At, target.At, t, goingForward: goingOut, seaLanes: seaLanes);
                        DrawFleetShip(ctx, target.ShipId, DeviceKindOf(target.Look), at, angle + bob * 0.04, dir, 0.92 * k, sailing: true);
                        taken.Add(ShipBox(target.ShipId, DeviceKindOf(target.Look), at, 0.92 * k));
                        onlineIdx++;
                    }
                    else
                    {
                        DrawCannonShip(ctx, target.At, (indukPt, muzzle), target.ShipId, DeviceKindOf(target.Look), offlineIdx, k);
                        offlineIdx++;
                    }
                }
            }
        }
        var spots = ships.Select(s => (Keep(new Rect(s.At.X - s.Label.Width / 2, s.At.Y - Math.Max(24 * k, ShipSprites.Box(ActiveTheme, s.ShipId, s.DeviceKind, k).Height + 2 * k) - s.Label.Height, s.Label.Width, s.Label.Height), size),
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

    /// <summary>Where the ferry terminal of this device's port is drawn.</summary>
    internal Rect TerminalBox(MapPoint port)
    {
        var view = View;
        return MapPlaces.TerminalBox(new Point(port.X * view.Scale + view.OffsetX, port.Y * view.Scale + view.OffsetY),
            MapPlaces.SeaSide(port), Math.Clamp(view.Scale, 0.55, 1.25));
    }

    private Rect ShipBox(string? shipId, string deviceKind, Point at, double scale)
    {
        var b = ShipSprites.Box(ActiveTheme, shipId, deviceKind, scale);
        var half = Math.Max(-b.X, b.Right); // the same room whichever way it sails
        return new Rect(at.X - half, at.Y + b.Y, half * 2, b.Height + 6 * scale);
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

    private void DrawFleetShip(DrawingContext ctx, string? shipId, string deviceKind, Point at, double turn, int dir, double scale, double opacity = 1.0, bool sailing = false)
    {
        if (!ShipSprites.IsPicture(ActiveTheme, shipId, deviceKind)) { DrawHull(ctx, shipId, deviceKind, at, turn, dir, scale, opacity); return; }
        turn = Math.Clamp(turn, -0.16, 0.16); // seen from the side: a ship pitches, it never climbs the map
        var box = ShipSprites.Box(ActiveTheme, shipId, deviceKind, scale);
        FleetEffects.Afloat(ctx, box, at, dir, scale, EffectiveAnimate ? _clock : 0, sailing && EffectiveAnimate,
            o => DrawHull(ctx, shipId, deviceKind, at, turn, dir, scale, opacity * o));
    }

    private void DrawHull(DrawingContext ctx, string? shipId, string deviceKind, Point at, double turn, int dir, double scale, double opacity)
    {
        if (ShipSprites.Draw(ctx, ActiveTheme, shipId, deviceKind, at, turn, dir, scale, Brush("Halo"), opacity)) return;
        DrawShip(ctx, at, turn, dir, 0.42 * scale, pirateFlag: shipId == "pirate_ship", opacity: opacity);
    }

    /// <summary>An offline device: the flagship ("induk") shells it, it breaks in two, goes down and comes back up.</summary>
    private void DrawCannonShip(DrawingContext ctx, MapPoint portAt, (Point At, Point Muzzle)? induk, string? shipId, string deviceKind, int index, double k, bool atHome = false)
    {
        var view = View;
        var anim = EffectiveAnimate;
        var side = atHome ? MapPlaces.SeaSide(portAt) : portAt.X < 400 ? 1 : -1;
        var picture = ShipSprites.IsPicture(ActiveTheme, shipId, deviceKind);
        var at = new Point((portAt.X + side * (picture ? 66 : 28)) * view.Scale + view.OffsetX, (portAt.Y + 14) * view.Scale + view.OffsetY);
        if (atHome) at = new Point(portAt.X * view.Scale + view.OffsetX + side * MapPlaces.Berth(k), portAt.Y * view.Scale + view.OffsetY + 12 * k);
        var bob = anim ? Math.Sin(_clock * 2.1 + index) : 0;
        at += new Vector(anim ? Math.Cos(_clock * 0.5 + index * 1.7) * 7 * k : 0, bob * 1.4 * k);
        var scale = 0.92 * k;
        if (!anim)
        {
            DrawFleetShip(ctx, shipId, deviceKind, at, 0, side, scale);
            return;
        }
        var box = ShipSprites.Box(ActiveTheme, shipId, deviceKind, scale);
        var muzzle = induk?.Muzzle ?? at + new Vector(-side * 95 * k, -30 * k);
        if (induk == null)
            using (ctx.PushTransform(Matrix.CreateScale(k * side, k) * Matrix.CreateTranslation(muzzle.X - 9 * k * side, muzzle.Y + 5 * k)))
            {
                ctx.DrawLine(CannonBarrelPen, new Point(-6, 0), new Point(9, -5));
                ctx.DrawEllipse(WoodHull, CannonWheelPen, new Point(-2, 4), 5, 5);
            }
        var art = ActiveTheme.ResolveShip(shipId, deviceKind).Art;
        var steel = string.Equals(art?.Material, "steel", StringComparison.OrdinalIgnoreCase);
        FleetEffects.Shelled(ctx, (_clock + index * 3.7) % FleetEffects.CycleSeconds, index, box, at, side, k, muzzle, steel, art?.Sink, bob * 0.05,
            (p, turn, o) => DrawHull(ctx, shipId, deviceKind, p, turn, side, scale, o),
            () => DrawFleetShip(ctx, shipId, deviceKind, at, bob * 0.05, side, scale));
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
            MapPlaces.DrawTowers(ctx);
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

    /// <summary>Gunung Kinabalu.</summary>
    private void DrawPeak(DrawingContext ctx, Point at)
    {
        ctx.DrawGeometry(Brush("FerryBand"), null, Geometry.Parse(FormattableString.Invariant($"M{at.X - 17},{at.Y} l11,-17 l4,4 l5,-7 l5,7 l10,13 Z")));
        ctx.DrawGeometry(Brush("Ferry"), null, Geometry.Parse(FormattableString.Invariant($"M{at.X - 1},{at.Y - 14.5} l4,-5.5 l3.5,5 l-3.5,2 Z")));
    }
}
