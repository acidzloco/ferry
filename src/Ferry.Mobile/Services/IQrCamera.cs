namespace Ferry.Mobile.Services;

/// <summary>One camera picture, in memory only. <see cref="Grey"/> (one byte per pixel) is reused after the callback returns.</summary>
/// <param name="Rotation">Degrees clockwise to turn it upright: 0, 90, 180 or 270.</param>
public readonly record struct CameraFrame(byte[] Grey, int Width, int Height, int Rotation);

/// <summary>The phone's camera, for the pairing scanner and nothing else.</summary>
public interface IQrCamera
{
    /// <summary>This phone has a camera.</summary>
    bool Exists { get; }
    /// <summary>Asks Android for the camera the first time; false when the owner refused. UI thread.</summary>
    Task<bool> AllowAsync();
    /// <summary>Runs the camera until the result is disposed. Both callbacks come on the camera's own thread.</summary>
    IDisposable Start(Action<CameraFrame> frame, Action<string> failed);
}

public sealed class NoCamera : IQrCamera
{
    public static readonly NoCamera Instance = new();
    public bool Exists => false;
    public Task<bool> AllowAsync() => Task.FromResult(false);
    public IDisposable Start(Action<CameraFrame> frame, Action<string> failed) => throw new NotSupportedException();
}

/// <summary>What the scanner page shows: the camera picture upright and small, as opaque grey pixels.</summary>
public sealed record ScanPicture(int[] Pixels, int Width, int Height)
{
    private const int LongSide = 640;

    public static ScanPicture From(CameraFrame f)
    {
        var step = Math.Max(1, (int)Math.Ceiling(Math.Max(f.Width, f.Height) / (double)LongSide));
        var (w, h) = (f.Width / step, f.Height / step);
        var turned = f.Rotation is 90 or 270;
        var (outW, outH) = turned ? (h, w) : (w, h);
        var pixels = new int[outW * outH];
        for (var y = 0; y < h; y++)
        {
            var row = y * step * f.Width;
            for (var x = 0; x < w; x++)
            {
                var g = f.Grey[row + x * step];
                var at = f.Rotation switch
                {
                    90 => x * outW + (outW - 1 - y),
                    180 => (h - 1 - y) * outW + (w - 1 - x),
                    270 => (w - 1 - x) * outW + y,
                    _ => y * outW + x,
                };
                pixels[at] = unchecked((int)0xFF000000) | g << 16 | g << 8 | g;
            }
        }
        return new ScanPicture(pixels, outW, outH);
    }
}
