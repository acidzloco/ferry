using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Ferry.Core.Sites;
using Ferry.Screen.Viewer;

namespace Ferry.App.Services;

/// <summary>
/// The last picture of each device's screen, small, for the Overview. In memory only and never written to disk: it can
/// show bank, trading or chat windows. Gone when Ferry closes or the site is deleted. Any thread.
/// </summary>
public sealed class LastScreens
{
    /// <summary>The longer side of a kept picture, in pixels.</summary>
    public const int MaxSide = 480;

    private readonly TimeProvider _time;
    private readonly SiteStore? _sites;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, (Bitmap Picture, DateTimeOffset At)> _pictures = [];

    /// <param name="sites">When given, only its sites have pictures and a deleted site's picture goes with it.</param>
    public LastScreens(TimeProvider time, SiteStore? sites = null)
    {
        _time = time;
        _sites = sites;
        if (sites != null) sites.Changed += DropDeleted;
    }

    public event Action<Guid>? Changed;

    public void Put(Guid site, DecodedFrame frame)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Bgra.Length < (long)frame.Width * frame.Height * 4) return;
        var picture = Shrink(frame);
        lock (_lock) _pictures[site] = (picture, _time.GetUtcNow());
        if (_sites != null && _sites.Sites.All(s => s.Id != site)) // deleted while its viewer was open
        {
            Remove(site);
            return;
        }
        Changed?.Invoke(site);
    }

    public (Bitmap Picture, DateTimeOffset At)? Get(Guid site)
    {
        lock (_lock) return _pictures.TryGetValue(site, out var p) ? p : null;
    }

    public void Remove(Guid site)
    {
        // Not disposed here: a page may still be drawing it.
        lock (_lock) if (!_pictures.Remove(site)) return;
        Changed?.Invoke(site);
    }

    private void DropDeleted()
    {
        var saved = _sites!.Sites.Select(s => s.Id).ToHashSet();
        List<Guid> gone;
        lock (_lock) gone = [.. _pictures.Keys.Where(id => !saved.Contains(id))];
        foreach (var id in gone) Remove(id);
    }

    /// <summary>At most <see cref="MaxSide"/> on the longer side; each pixel is the average of the ones it covers.</summary>
    private static Bitmap Shrink(DecodedFrame frame)
    {
        int fw = frame.Width, fh = frame.Height;
        var scale = Math.Min(1, (double)MaxSide / Math.Max(fw, fh));
        int w = Math.Max(1, (int)Math.Round(fw * scale)), h = Math.Max(1, (int)Math.Round(fh * scale));
        var small = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            int y0 = (int)((long)y * fh / h), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * fh / h));
            for (var x = 0; x < w; x++)
            {
                int x0 = (int)((long)x * fw / w), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * fw / w));
                int b = 0, g = 0, r = 0, n = (y1 - y0) * (x1 - x0);
                for (var sy = y0; sy < y1; sy++)
                    for (int at = (sy * fw + x0) * 4, end = (sy * fw + x1) * 4; at < end; at += 4)
                    {
                        b += frame.Bgra[at];
                        g += frame.Bgra[at + 1];
                        r += frame.Bgra[at + 2];
                    }
                var to = (y * w + x) * 4;
                (small[to], small[to + 1], small[to + 2], small[to + 3]) = ((byte)(b / n), (byte)(g / n), (byte)(r / n), 255);
            }
        }
        var picture = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var fb = picture.Lock();
        for (var y = 0; y < h; y++) Marshal.Copy(small, y * w * 4, fb.Address + y * fb.RowBytes, w * 4);
        return picture;
    }

    /// <summary>"just now", "12 min ago", "3 h ago", "2 d ago".</summary>
    public static string Age(TimeSpan t) => t switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalHours: < 1 } => $"{(int)t.TotalMinutes} min ago",
        { TotalDays: < 1 } => $"{(int)t.TotalHours} h ago",
        _ => $"{(int)t.TotalDays} d ago",
    };
}
