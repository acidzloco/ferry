// Ferry ScreenHarness — a manual bench for the Windows capture path.
//
//   --pattern [seconds]            Synthetic moving test pattern through the NV12 path. Never touches the screen.
//   --monitors                     Lists monitors (names, positions, adapters). Reads no pixels.
//   --capture <seconds> <out.bmp>  CAPTURES THE REAL SCREEN. For the owner to run on their own machine only;
//                                  never run by tests, CI or automation. Saves the last frame as a BMP.
using System.Diagnostics;
using Ferry.Screen.Host;
using Ferry.Screen.Windows.Capture;

if (args.Length == 0) return Usage();
switch (args[0])
{
    case "--pattern":
        return Pattern(args.Length > 1 ? double.Parse(args[1]) : 3);
    case "--monitors":
        foreach (var m in DxgiDuplicationSet.ListMonitors())
            Console.WriteLine($"Monitor {m.Index + 1}: {m.Rect.Width}x{m.Rect.Height} at ({m.Rect.X},{m.Rect.Y}) {m.Rotation} on {m.Adapter}");
        return 0;
    case "--capture" when args.Length >= 3:
        return Capture(double.Parse(args[1].TrimEnd('s')), args[2], args.Length > 3 ? int.Parse(args[3]) - 1 : null);
    default:
        return Usage();
}

static int Usage()
{
    Console.Error.WriteLine("Usage: ScreenHarness --pattern [seconds] | --monitors | --capture <seconds> <out.bmp> [monitor]");
    return 2;
}

static int Pattern(double seconds)
{
    const int w = 1920, h = 1080;
    var bgra = new byte[w * h * 4];
    var nv12 = new byte[Nv12.Size(w, h)];
    var sw = Stopwatch.StartNew();
    var frames = 0;
    var convert = TimeSpan.Zero;
    while (sw.Elapsed.TotalSeconds < seconds)
    {
        var shift = frames * 8;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var bar = ((x + shift) / 240) % 8;
                bgra[i] = (byte)((bar & 1) * 255);
                bgra[i + 1] = (byte)((bar >> 1 & 1) * 255);
                bgra[i + 2] = (byte)((bar >> 2 & 1) * 255);
                bgra[i + 3] = 255;
            }
        var t = Stopwatch.StartNew();
        Nv12.FromBgra(bgra, w, h, w * 4, nv12);
        convert += t.Elapsed;
        frames++;
    }
    Console.WriteLine($"pattern: {frames} frames of {w}x{h} in {sw.Elapsed.TotalSeconds:F1}s ({frames / sw.Elapsed.TotalSeconds:F1} fps incl. drawing); NV12 {convert.TotalMilliseconds / frames:F1} ms/frame");
    return 0;
}

static int Capture(double seconds, string outPath, int? monitor)
{
    Console.WriteLine("WARNING: this captures your REAL screen (everything visible on it) for " + seconds + "s");
    Console.WriteLine("         and saves the last frame to " + Path.GetFullPath(outPath) + ". Close anything private now.");
    Console.WriteLine("         Starting in 5 seconds — press Ctrl+C to cancel.");
    Thread.Sleep(5000);

    using var capture = new DesktopDuplicationCapture(monitor is { } m ? new ScreenScope(m) : ScreenScope.AllMonitors);
    var unavailable = 0;
    capture.Unavailable += reason => { unavailable++; Console.WriteLine($"unavailable: {reason}"); };
    var sw = Stopwatch.StartNew();
    int frames = 0, empty = 0;
    var slowest = TimeSpan.Zero;
    CapturedFrame? last = null;
    while (sw.Elapsed.TotalSeconds < seconds)
    {
        var t = Stopwatch.StartNew();
        var f = capture.Next(TimeSpan.FromMilliseconds(33));
        if (t.Elapsed > slowest) slowest = t.Elapsed;
        if (f == null) { empty++; Thread.Sleep(50); continue; }
        frames++;
        last = f;
    }
    Console.WriteLine($"capture: {capture.Width}x{capture.Height}, {frames} frames ({frames / sw.Elapsed.TotalSeconds:F1}/s), " +
        $"{empty} unavailable polls, {unavailable} loss events, slowest Next {slowest.TotalMilliseconds:F0} ms");
    if (last != null) WriteBmp(outPath, last);
    return 0;
}

static void WriteBmp(string path, CapturedFrame f)
{
    using var s = File.Create(path);
    using var b = new BinaryWriter(s);
    var size = f.Width * f.Height * 4;
    b.Write((ushort)0x4D42); b.Write(54 + size); b.Write(0); b.Write(54);
    b.Write(40); b.Write(f.Width); b.Write(-f.Height); b.Write((ushort)1); b.Write((ushort)32);
    b.Write(0); b.Write(size); b.Write(2835); b.Write(2835); b.Write(0); b.Write(0);
    b.Write(f.Bgra.Span[..size]);
}
