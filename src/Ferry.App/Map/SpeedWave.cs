using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Ferry.App.Map;

/// <summary>A small line of water: flat when nothing moves, higher the faster it goes. It redraws only when the speed
/// value changes (Ferry's own tick), so it costs nothing at rest.</summary>
public sealed class SpeedWave : Control
{
    public static readonly StyledProperty<double> SpeedProperty = AvaloniaProperty.Register<SpeedWave, double>(nameof(Speed));
    private double _phase;

    static SpeedWave() => AffectsRender<SpeedWave>(SpeedProperty);

    /// <summary>Bytes per second.</summary>
    public double Speed { get => GetValue(SpeedProperty); set => SetValue(SpeedProperty, value); }

    /// <summary>1 KB/s is a ripple, 100 MB/s and more is the full height.</summary>
    internal static double Height01(double speed) => speed < 1 ? 0 : Math.Clamp(Math.Log10(speed / 100) / 6, 0.12, 1);

    public override void Render(DrawingContext ctx)
    {
        if (Bounds.Width < 4 || Bounds.Height < 4) return;
        _phase += 0.9;
        var mid = Bounds.Height / 2;
        var high = Height01(Speed) * (mid - 2);
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(new Point(0, mid), false);
            for (double x = 0; x <= Bounds.Width; x += 4)
                s.LineTo(new Point(x, mid + Math.Sin(x / 13 + _phase) * high * (0.7 + 0.3 * Math.Sin(x / 37))));
            s.EndFigure(false);
        }
        var brush = this.TryFindResource(high > 0 ? "Ferry.Mint" : "Ferry.Line", ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;
        ctx.DrawGeometry(null, new Pen(brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
    }
}
