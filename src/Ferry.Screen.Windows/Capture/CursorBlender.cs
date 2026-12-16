namespace Ferry.Screen.Windows.Capture;

/// <summary>DXGI_OUTDUPL_POINTER_SHAPE_TYPE.</summary>
public enum PointerShapeType { Monochrome = 1, Color = 2, MaskedColor = 4 }

/// <param name="Height">For Monochrome: twice the cursor height (AND mask rows, then XOR mask rows).</param>
public sealed record PointerShape(PointerShapeType Type, int Width, int Height, int Pitch, int HotX, int HotY, byte[] Data);

/// <summary>Where the cursor is, in picture coordinates (its top-left corner), updated by the capture.</summary>
public sealed class PointerState
{
    public bool Visible;
    public int X, Y;
    public double Scale = 1;
    public int Output = -1;
    public PointerShape? Shape;
}

/// <summary>Draws the mouse cursor into a BGRA picture (scaled down with the picture).</summary>
public static class CursorBlender
{
    public static void Blend(Span<byte> canvas, int w, int h, int stride, int x, int y, PointerShape shape, double scale)
    {
        var cursorH = shape.Type == PointerShapeType.Monochrome ? shape.Height / 2 : shape.Height;
        var dw = Math.Max(1, (int)Math.Round(shape.Width * scale));
        var dh = Math.Max(1, (int)Math.Round(cursorH * scale));
        for (var cy = 0; cy < dh; cy++)
        {
            var py = y + cy;
            if (py < 0 || py >= h) continue;
            var sy = Math.Min(cursorH - 1, cy * cursorH / dh);
            for (var cx = 0; cx < dw; cx++)
            {
                var px = x + cx;
                if (px < 0 || px >= w) continue;
                var sx = Math.Min(shape.Width - 1, cx * shape.Width / dw);
                var d = canvas.Slice(py * stride + px * 4, 4);
                switch (shape.Type)
                {
                    case PointerShapeType.Monochrome:
                    {
                        var bit = (byte)(0x80 >> (sx & 7));
                        var and = (shape.Data[sy * shape.Pitch + sx / 8] & bit) != 0 ? (byte)0xFF : (byte)0;
                        var xor = (shape.Data[(sy + cursorH) * shape.Pitch + sx / 8] & bit) != 0 ? (byte)0xFF : (byte)0;
                        for (var i = 0; i < 3; i++) d[i] = (byte)((d[i] & and) ^ xor);
                        break;
                    }
                    case PointerShapeType.Color:
                    {
                        var s = shape.Data.AsSpan(sy * shape.Pitch + sx * 4, 4);
                        var a = s[3];
                        for (var i = 0; i < 3; i++) d[i] = (byte)((s[i] * a + d[i] * (255 - a) + 127) / 255);
                        break;
                    }
                    default: // MaskedColor: alpha 0 = replace, 0xFF = XOR with the screen
                    {
                        var s = shape.Data.AsSpan(sy * shape.Pitch + sx * 4, 4);
                        for (var i = 0; i < 3; i++) d[i] = s[3] == 0 ? s[i] : (byte)(d[i] ^ s[i]);
                        break;
                    }
                }
            }
        }
    }
}
