using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Ferry.App.Map;
using Ferry.Themes;

namespace Ferry.App.Views;

/// <summary>Draws a single ship from the active <see cref="LoadedFleetTheme"/> inside a sea-tinted preview frame.</summary>
public sealed class ShipPreviewControl : Control
{
    private const double SpritePictureBase = 124.0;
    private const double SpriteSvgWidth = 56.0;
    private const double SpriteSvgHeight = 28.0;

    public static readonly StyledProperty<LoadedFleetTheme?> FleetThemeProperty =
        AvaloniaProperty.Register<ShipPreviewControl, LoadedFleetTheme?>(nameof(FleetTheme));

    public static readonly StyledProperty<string?> ShipIdProperty =
        AvaloniaProperty.Register<ShipPreviewControl, string?>(nameof(ShipId));

    public static readonly StyledProperty<string> DeviceKindProperty =
        AvaloniaProperty.Register<ShipPreviewControl, string>(nameof(DeviceKind), "desktop");

    static ShipPreviewControl()
    {
        AffectsRender<ShipPreviewControl>(FleetThemeProperty, ShipIdProperty, DeviceKindProperty);
    }

    public ShipPreviewControl()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public LoadedFleetTheme? FleetTheme { get => GetValue(FleetThemeProperty); set => SetValue(FleetThemeProperty, value); }
    public string? ShipId { get => GetValue(ShipIdProperty); set => SetValue(ShipIdProperty, value); }
    public string DeviceKind { get => GetValue(DeviceKindProperty); set => SetValue(DeviceKindProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        if (Bounds.Width < 2 || Bounds.Height < 2) return;

        var rect = new Rect(Bounds.Size);
        var sea1 = ResolveColor("Ferry.Map.Sea1", Color.Parse("#0a181b"));
        var sea2 = ResolveColor("Ferry.Map.Sea2", Color.Parse("#10292d"));
        var wave = ResolveBrush("Ferry.Map.Wave", Brushes.SlateGray);
        var halo = ResolveBrush("Ferry.Map.Halo", Brushes.Transparent);

        var bg = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(sea1, 0),
                new GradientStop(sea2, 1),
            ],
        };
        ctx.DrawRectangle(bg, null, rect, 8, 8);

        var theme = FleetTheme ?? FleetThemeLoader.Default;
        var kind = string.IsNullOrWhiteSpace(DeviceKind) ? "desktop" : DeviceKind;
        var def = theme.ResolveShip(ShipId, kind);
        var clampedScale = Math.Clamp(def.Scale, 0.5, 2.0);

        var padX = Math.Max(6, rect.Width * 0.08);
        var padY = Math.Max(6, rect.Height * 0.10);
        var availW = Math.Max(8, rect.Width - padX * 2);
        var availH = Math.Max(8, rect.Height - padY * 2);
        var cx = rect.Width / 2;
        var cy = rect.Height / 2;

        Point at;
        double baseScale;
        double waterY;

        if (def.Art is { } art)
        {
            var box = art.Box is { Length: 4 } b ? b : [0.05, 0.1, 0.95, 0.9];
            var bw = Math.Max(0.2, box[2] - box[0]);
            var bh = Math.Max(0.2, box[3] - box[1]);
            var u = Math.Min(availW / bw, availH / bh);
            baseScale = u / (SpritePictureBase * clampedScale);
            var boxMidX = (box[0] + box[2]) / 2.0;
            var boxMidY = (box[1] + box[3]) / 2.0;
            at = new Point(cx - (boxMidX - 0.5) * u, cy - (boxMidY - art.Waterline) * u);
            waterY = Math.Clamp(at.Y, rect.Height * 0.35, rect.Height - 6);
        }
        else
        {
            baseScale = Math.Min(availW / SpriteSvgWidth, availH / SpriteSvgHeight) / clampedScale;
            at = new Point(cx, cy);
            waterY = rect.Height * 0.68;
        }

        var wavePen = new Pen(wave, 1.2, new DashStyle([5, 4], 0), PenLineCap.Round);
        ctx.DrawLine(wavePen, new Point(10, waterY), new Point(rect.Width - 10, waterY));

        ShipSprites.Draw(ctx, theme, def.Id, kind, at, 0, 1, baseScale, halo);
    }

    private IBrush ResolveBrush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush b ? b : fallback;

    private Color ResolveColor(string key, Color fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is ISolidColorBrush b ? b.Color : fallback;
}
