using Ferry.Screen.Host;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Ferry.Screen.Windows.Capture;

public sealed record MonitorInfo(int Index, string Name, OutputRect Rect, ScreenRotation Rotation, string Adapter);

/// <summary>
/// DXGI Desktop Duplication of the monitors in scope. Each monitor is duplicated on a D3D11 device created on the
/// adapter that owns it (hybrid-GPU laptops), scaled on that GPU by mip generation, read back through a staging
/// texture and composed on the CPU.
/// The process must be per-monitor DPI aware (PerMonitorV2 in app.manifest): otherwise Windows reports scaled
/// monitor positions while the duplicated images stay at full size (the composer still resamples them to fit).
/// </summary>
public sealed class DxgiDuplicationSet : IDuplicationSet
{
    private static readonly FeatureLevel[] Levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];

    private sealed class Gpu(ID3D11Device device, ID3D11DeviceContext context) : IDisposable
    {
        public ID3D11Device Device { get; } = device;
        public ID3D11DeviceContext Context { get; } = context;
        public void Dispose() { Context.Dispose(); Device.Dispose(); }
    }

    private sealed class Output(IDXGIOutput1 output1, IDXGIOutput5? output5, Gpu gpu, OutputRect rect, ScreenRotation rotation, Placement place)
        : IDisposable
    {
        public IDXGIOutput1 Output1 { get; } = output1;
        public IDXGIOutput5? Output5 { get; } = output5;
        public Gpu Gpu { get; } = gpu;
        public OutputRect Rect { get; } = rect;
        public ScreenRotation Rotation { get; } = rotation;
        public Placement Place { get; } = place;
        public IDXGIOutputDuplication? Dup;
        public ID3D11Texture2D? Mip, Staging;
        public ID3D11ShaderResourceView? Srv;
        public uint TexW, TexH;

        public void DropTextures()
        {
            Srv?.Dispose(); Mip?.Dispose(); Staging?.Dispose();
            Srv = null; Mip = null; Staging = null; TexW = TexH = 0;
        }

        public void Dispose()
        {
            DropTextures();
            Dup?.Dispose();
            Output5?.Dispose();
            Output1.Dispose();
        }
    }

    private readonly List<Output> _outputs = [];
    private readonly List<Gpu> _gpus = [];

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

            var gpuByAdapter = new Dictionary<IDXGIAdapter1, Gpu>();
            for (var n = 0; n < chosen.Count; n++)
            {
                var c = chosen[n];
                if (!gpuByAdapter.TryGetValue(c.Adapter, out var gpu))
                {
                    var r = D3D11.D3D11CreateDevice(c.Adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, Levels,
                        out ID3D11Device device, out ID3D11DeviceContext context);
                    if (r.Failure) throw new CaptureLostException($"Could not open the graphics adapter (0x{r.Code:X8})");
                    gpu = new Gpu(device, context);
                    gpuByAdapter[c.Adapter] = gpu;
                    _gpus.Add(gpu);
                }
                var output1 = c.Output.QueryInterface<IDXGIOutput1>();
                var output5 = c.Output.QueryInterfaceOrNull<IDXGIOutput5>();
                _outputs.Add(new Output(output1, output5, gpu, c.Rect, c.Rotation, Layout.Placements[n]));
            }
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
            try
            {
                o.Dup ??= Duplicate(o);
                var r = o.Dup.AcquireNextFrame(i == 0 ? (uint)Math.Max(0, timeoutMs) : 0, out var info, out var resource);
                if (r == Vortice.DXGI.ResultCode.WaitTimeout) continue;
                if (r.Failure)
                {
                    o.Dup.Dispose();
                    o.Dup = null;
                    throw new CaptureLostException(CaptureErrors.Describe(r.Code));
                }
                try
                {
                    if (info.LastPresentTime != 0 && resource != null)
                    {
                        using var texture = resource.QueryInterface<ID3D11Texture2D>();
                        CopyOut(o, texture, canvas, canvasW, canvasH, stride, offX, offY);
                        any = true;
                    }
                    UpdatePointer(o, i, info, pointer, offX, offY);
                }
                finally
                {
                    resource?.Dispose();
                    o.Dup?.ReleaseFrame();
                }
            }
            catch (SharpGenException e)
            {
                o.Dup?.Dispose();
                o.Dup = null;
                throw new CaptureLostException(CaptureErrors.Describe(e.HResult));
            }
        }
        return any;
    }

    private static IDXGIOutputDuplication Duplicate(Output o)
    {
        // DuplicateOutput1 with an 8-bit format keeps HDR desktops readable; it needs per-monitor DPI awareness,
        // so fall back to DuplicateOutput.
        if (o.Output5 != null)
        {
            try { return o.Output5.DuplicateOutput1(o.Gpu.Device, [Format.B8G8R8A8_UNorm]); }
            catch (SharpGenException) { /* fall back */ }
        }
        return o.Output1.DuplicateOutput(o.Gpu.Device);
    }

    private unsafe void CopyOut(Output o, ID3D11Texture2D texture, Span<byte> canvas, int canvasW, int canvasH, int stride, int offX, int offY)
    {
        var desc = texture.Description;
        if (desc.Format != Format.B8G8R8A8_UNorm) throw new CaptureLostException($"desktop format {desc.Format} not supported");
        var level = (uint)Layout.Level;
        var ctx = o.Gpu.Context;
        if (o.TexW != desc.Width || o.TexH != desc.Height)
        {
            o.DropTextures();
            var dev = o.Gpu.Device;
            if (level > 0)
            {
                var mipDesc = new Texture2DDescription(Format.B8G8R8A8_UNorm, desc.Width, desc.Height, 1, level + 1,
                    BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0,
                    ResourceOptionFlags.GenerateMips);
                o.Mip = dev.CreateTexture2D(in mipDesc);
                o.Srv = dev.CreateShaderResourceView(o.Mip, null);
            }
            var stagingDesc = new Texture2DDescription(Format.B8G8R8A8_UNorm, Math.Max(1, desc.Width >> (int)level),
                Math.Max(1, desc.Height >> (int)level), 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, 1, 0,
                ResourceOptionFlags.None);
            o.Staging = dev.CreateTexture2D(in stagingDesc);
            o.TexW = desc.Width;
            o.TexH = desc.Height;
        }

        if (level == 0) ctx.CopyResource(o.Staging!, texture);
        else
        {
            ctx.CopySubresourceRegion(o.Mip!, 0, 0, 0, 0, texture, 0, null);
            ctx.GenerateMips(o.Srv!);
            ctx.CopySubresourceRegion(o.Staging!, 0, 0, 0, 0, o.Mip!, level, null);
        }

        var w = (int)Math.Max(1, desc.Width >> (int)level);
        var h = (int)Math.Max(1, desc.Height >> (int)level);
        var map = ctx.Map(o.Staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var src = new ReadOnlySpan<byte>((void*)map.DataPointer, (int)map.RowPitch * h);
            // Placements are upright desktop rectangles; Blit turns the native image to match.
            FrameComposer.Blit(src, w, h, (int)map.RowPitch, canvas, canvasW, canvasH, stride,
                o.Place.X + offX, o.Place.Y + offY, o.Place.Width, o.Place.Height, o.Rotation);
        }
        finally
        {
            ctx.Unmap(o.Staging!, 0);
        }
    }

    private unsafe void UpdatePointer(Output o, int index, OutduplFrameInfo info, PointerState pointer, int offX, int offY)
    {
        var scale = Layout.Scale;
        if (info.LastMouseUpdateTime != 0)
        {
            bool visible = info.PointerPosition.Visible;
            if (visible || pointer.Output == index)
            {
                pointer.Visible = visible;
                pointer.Output = index;
                pointer.X = (int)Math.Round((o.Rect.X - Layout.OriginX + info.PointerPosition.Position.X) * scale) + offX;
                pointer.Y = (int)Math.Round((o.Rect.Y - Layout.OriginY + info.PointerPosition.Position.Y) * scale) + offY;
                pointer.Scale = scale;
            }
        }
        if (info.PointerShapeBufferSize == 0 || o.Dup == null) return;
        var buffer = new byte[info.PointerShapeBufferSize];
        fixed (byte* p = buffer)
        {
            var r = o.Dup.GetFramePointerShape((uint)buffer.Length, (IntPtr)p, out _, out var shape);
            if (r.Success)
                pointer.Shape = new PointerShape((PointerShapeType)shape.Type, (int)shape.Width, (int)shape.Height,
                    (int)shape.Pitch, shape.HotSpot.X, shape.HotSpot.Y, buffer);
        }
    }

    public void Dispose()
    {
        foreach (var o in _outputs) o.Dispose();
        _outputs.Clear();
        foreach (var g in _gpus) g.Dispose();
        _gpus.Clear();
    }
}
