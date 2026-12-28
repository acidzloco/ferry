using Ferry.Screen.Host;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Ferry.Screen.Windows.Capture;

public sealed record MonitorInfo(int Index, string Name, OutputRect Rect, ScreenRotation Rotation, string Adapter);

/// <summary>
/// DXGI Desktop Duplication of the monitors in scope, through <see cref="SharedMonitor"/> (one duplication per monitor for the
/// whole program). Each monitor is scaled on its own GPU by mip generation, read back through a staging texture and composed on the CPU.
/// The process must be per-monitor DPI aware (PerMonitorV2 in app.manifest): otherwise Windows reports scaled
/// monitor positions while the duplicated images stay at full size (the composer still resamples them to fit).
/// </summary>
public sealed class DxgiDuplicationSet : IDuplicationSet
{
    private static readonly FeatureLevel[] Levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];

    private sealed class Output(SharedMonitor monitor, OutputRect rect, ScreenRotation rotation, Placement place) : IDisposable
    {
        public SharedMonitor Monitor { get; } = monitor;
        public OutputRect Rect { get; } = rect;
        public ScreenRotation Rotation { get; } = rotation;
        public Placement Place { get; } = place;
        public SharedMonitor.Reader Reader { get; } = new();

        public void Dispose()
        {
            Monitor.Close(Reader);
        }
    }

    private readonly List<Output> _outputs = [];

    public DxgiDuplicationSet(ScreenScope scope, int maxWidth, int maxHeight)
    {
        var found = Enumerate();
        try
        {
            var chosen = scope.MonitorIndex is { } index
                ? found.Where(f => f.Index == index).ToList()
                : found;
            if (chosen.Count == 0)
                throw new CaptureLostException(scope.MonitorIndex is { } i ? $"Monitor {i + 1} is not connected" : "No monitor found");
            Layout = CaptureLayout.Compute(chosen.Select(c => c.Rect).ToList(), maxWidth, maxHeight);

            for (var n = 0; n < chosen.Count; n++)
                _outputs.Add(new Output(SharedMonitor.Open(chosen[n].Name, chosen[n].Adapter, chosen[n].Output, chosen[n].Rect, chosen[n].Rotation),
                    chosen[n].Rect, chosen[n].Rotation, Layout.Placements[n]));
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            foreach (var f in found) f.Output.Dispose();
            foreach (var a in found.Select(f => f.Adapter).Distinct()) a.Dispose();
        }
    }

    public CaptureLayout Layout { get; } = null!;

    /// <summary>The monitors Windows shows, in the order Ferry numbers them (Monitor 1, 2, …).</summary>
    public static IReadOnlyList<MonitorInfo> ListMonitors()
    {
        var found = Enumerate();
        try
        {
            return found.Select(f => new MonitorInfo(f.Index, f.Name, f.Rect, f.Rotation, f.Adapter.Description1.Description)).ToList();
        }
        finally
        {
            foreach (var f in found) f.Output.Dispose();
            foreach (var a in found.Select(f => f.Adapter).Distinct()) a.Dispose();
        }
    }

    private sealed record Found(int Index, IDXGIAdapter1 Adapter, IDXGIOutput Output, string Name, OutputRect Rect, ScreenRotation Rotation);

    private static List<Found> Enumerate()
    {
        var found = new List<Found>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            var used = false;
            for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                var d = output.Description;
                if (!d.AttachedToDesktop) { output.Dispose(); continue; }
                var rc = d.DesktopCoordinates;
                var rotation = d.Rotation switch
                {
                    ModeRotation.Rotate90 => ScreenRotation.Rotate90,
                    ModeRotation.Rotate180 => ScreenRotation.Rotate180,
                    ModeRotation.Rotate270 => ScreenRotation.Rotate270,
                    _ => ScreenRotation.Identity,
                };
                found.Add(new Found(found.Count, adapter, output, d.DeviceName,
                    new OutputRect(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top), rotation));
                used = true;
            }
            if (!used) adapter.Dispose();
        }
        return found;
    }

    public bool Acquire(Span<byte> canvas, int canvasW, int canvasH, int stride, int offX, int offY, int timeoutMs, PointerState pointer)
    {
        var any = false;
        for (var i = 0; i < _outputs.Count; i++)
        {
            var o = _outputs[i];
            lock (o.Monitor.Gate)
            {
                var (image, mouse) = o.Monitor.Poll(o.Reader, i == 0 ? Math.Max(0, timeoutMs) : 0);
                if (image)
                {
                    CopyOut(o, canvas, canvasW, canvasH, stride, offX, offY);
                    any = true;
                }
                if (mouse) UpdatePointer(o, i, pointer, offX, offY);
            }
        }
        return any;
    }

    private unsafe void CopyOut(Output o, Span<byte> canvas, int canvasW, int canvasH, int stride, int offX, int offY)
    {
        o.Monitor.Read(o.Reader, Layout.Level, (data, pitch, w, h, state) =>
        {
            // Placements are upright desktop rectangles; Blit turns the native image to match.
            fixed (byte* c = &System.Runtime.InteropServices.MemoryMarshal.GetReference(state))
                FrameComposer.Blit(new ReadOnlySpan<byte>((void*)data, pitch * h), w, h, pitch, new Span<byte>(c, state.Length), canvasW, canvasH, stride,
                    o.Place.X + offX, o.Place.Y + offY, o.Place.Width, o.Place.Height, o.Rotation);
        }, canvas);
    }

    private void UpdatePointer(Output o, int index, PointerState pointer, int offX, int offY)
    {
        var scale = Layout.Scale;
        var (visible, x, y, shape) = o.Monitor.Mouse;
        if (visible || pointer.Output == index)
        {
            pointer.Visible = visible;
            pointer.Output = index;
            pointer.X = (int)Math.Round((o.Rect.X - Layout.OriginX + x) * scale) + offX;
            pointer.Y = (int)Math.Round((o.Rect.Y - Layout.OriginY + y) * scale) + offY;
            pointer.Scale = scale;
        }
        // Only the monitor the mouse is on knows its shape.
        if (shape != null && (visible || pointer.Shape == null)) pointer.Shape = shape;
    }

    public void Dispose()
    {
        foreach (var o in _outputs) o.Dispose();
        _outputs.Clear();
    }
}
