namespace Ferry.Screen.Windows.Capture;

/// <summary>A monitor's rectangle on the Windows desktop (may be negative for monitors left of / above the main one).</summary>
public readonly record struct OutputRect(int X, int Y, int Width, int Height);

/// <summary>Where one monitor lands in the scaled picture.</summary>
public readonly record struct Placement(int X, int Y, int Width, int Height);

public enum ScreenRotation { Identity, Rotate90, Rotate180, Rotate270 }

/// <summary>
/// The scaled picture for a set of monitors: <see cref="Scale"/> keeps the aspect ratio and fits the limits (never
/// enlarges). The GPU first halves <see cref="Level"/> times (mip levels); the CPU resamples the rest (ratio 1–2).
/// Sizes are even for the H.264 encoder.
/// </summary>
public sealed record CaptureLayout(int Level, double Scale, int Width, int Height, int OriginX, int OriginY, IReadOnlyList<Placement> Placements)
{
    public static CaptureLayout Compute(IReadOnlyList<OutputRect> outputs, int maxWidth, int maxHeight)
    {
        if (outputs.Count == 0) throw new ArgumentException("No monitors.", nameof(outputs));
        var left = outputs.Min(o => o.X);
        var top = outputs.Min(o => o.Y);
        var width = outputs.Max(o => o.X + o.Width) - left;
        var height = outputs.Max(o => o.Y + o.Height) - top;
        var scale = Math.Min(1.0, Math.Min((double)maxWidth / width, (double)maxHeight / height));
        var level = 0;
        while ((1 << (level + 1)) * scale <= 1.0 + 1e-9) level++;
        int S(int v) => (int)Math.Round(v * scale);
        var placements = outputs.Select(o => new Placement(
            S(o.X - left), S(o.Y - top), Math.Max(1, S(o.Width)), Math.Max(1, S(o.Height)))).ToList();
        var w = Math.Max(2, (int)Math.Floor(width * scale + 1e-9) & ~1);
        var h = Math.Max(2, (int)Math.Floor(height * scale + 1e-9) & ~1);
        return new CaptureLayout(level, scale, w, h, left, top, placements);
    }
}
