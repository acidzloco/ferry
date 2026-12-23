using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Ferry.App.Controls;

/// <summary>Draws a QR code: always black on white with the quiet zone cameras need, in the dark theme too.</summary>
public sealed class QrView : Control
{
    private const int Quiet = 4;
    public static readonly StyledProperty<bool[,]?> CodeProperty = AvaloniaProperty.Register<QrView, bool[,]?>(nameof(Code));

    static QrView() => AffectsRender<QrView>(CodeProperty);

    public bool[,]? Code { get => GetValue(CodeProperty); set => SetValue(CodeProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Code is not { } code) return;
        var rows = code.GetLength(0);
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        // Whole device pixels per square, or neighbouring squares get hairlines between them.
        var square = Math.Max(1, Math.Floor(Math.Min(Bounds.Width, Bounds.Height) * scale / (rows + 2 * Quiet))) / scale;
        var size = square * (rows + 2 * Quiet);
        var left = Math.Floor((Bounds.Width - size) / 2 * scale) / scale;
        var top = Math.Floor((Bounds.Height - size) / 2 * scale) / scale;
        context.FillRectangle(Brushes.White, new Rect(left, top, size, size));
        var dark = new StreamGeometry();
        using (var g = dark.Open())
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < code.GetLength(1); x++)
                {
                    if (!code[y, x]) continue;
                    var end = x;
                    while (end + 1 < code.GetLength(1) && code[y, end + 1]) end++;
                    var (x0, x1, y0) = (left + (x + Quiet) * square, left + (end + 1 + Quiet) * square, top + (y + Quiet) * square);
                    g.BeginFigure(new Point(x0, y0), true);
                    g.LineTo(new Point(x1, y0));
                    g.LineTo(new Point(x1, y0 + square));
                    g.LineTo(new Point(x0, y0 + square));
                    g.EndFigure(true);
                    x = end;
                }
        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
            context.DrawGeometry(Brushes.Black, null, dark);
    }
}
