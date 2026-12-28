using Ferry.Screen.Host;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Ferry.Screen.Windows.Capture;

/// <summary>
/// One monitor's Desktop Duplication, shared by every capture in this program. Windows gives a program only one per monitor:
/// a second (somebody on "All monitors" while another watches Monitor 1, or one in Full HD and one in 4K) is refused with
/// E_INVALIDARG. The newest picture stays on the graphics card and each reader takes it from there in its own size.
/// When the capture is lost, every reader is told once (CaptureLostException) and opens a new one.
/// </summary>
internal sealed class SharedMonitor
{
    /// <summary>What one capture has taken so far.</summary>
    internal sealed class Reader
    {
        internal long Image, Pointer;
        internal ID3D11Texture2D? Staging;
        internal uint W, H;
        internal bool Closed;
    }

    public delegate void Pixels(nint data, int pitch, int width, int height, Span<byte> state);

    private static readonly FeatureLevel[] Levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
    private static readonly Lock Registry = new(); // taken before a Gate, never inside one
    private static readonly Dictionary<string, SharedMonitor> Live = [];

    private readonly string _name;
    private readonly OutputRect _rect;
    private readonly ScreenRotation _rotation;
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIOutput1 _output1;
    private readonly IDXGIOutput5? _output5;
    private IDXGIOutputDuplication? _dup;
    private ID3D11Texture2D? _latest;
    private ID3D11ShaderResourceView? _view;
    private uint _w, _h;
    private long _image, _pointer, _smaller;
    private int _readers;
    private volatile bool _dead;

    /// <summary>Held for every use: the graphics context takes one caller at a time.</summary>
    public object Gate { get; } = new();

    /// <summary>The mouse on this monitor, in its own pixels.</summary>
    public (bool Visible, int X, int Y, PointerShape? Shape) Mouse { get; private set; }

    private SharedMonitor(string name, IDXGIAdapter1 adapter, IDXGIOutput output, OutputRect rect, ScreenRotation rotation)
    {
        (_name, _rect, _rotation) = (name, rect, rotation);
        var r = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, Levels, out ID3D11Device device, out ID3D11DeviceContext context);
        if (r.Failure) throw new CaptureLostException($"Could not open the graphics adapter (0x{r.Code:X8})");
        (_device, _context) = (device, context);
        _output1 = output.QueryInterface<IDXGIOutput1>();
        _output5 = output.QueryInterfaceOrNull<IDXGIOutput5>();
    }

    public static SharedMonitor Open(string name, IDXGIAdapter1 adapter, IDXGIOutput output, OutputRect rect, ScreenRotation rotation)
    {
        lock (Registry)
        {
            if (Live.TryGetValue(name, out var there))
            {
                if (!there._dead && there._rect == rect && there._rotation == rotation) { there._readers++; return there; }
                lock (there.Gate) there.Die(); // the display changed: its readers find out and come back here
            }
            return Live[name] = new SharedMonitor(name, adapter, output, rect, rotation) { _readers = 1 };
        }
    }

    public void Close(Reader reader)
    {
        lock (Registry)
        {
            if (reader.Closed) return;
            reader.Closed = true;
            lock (Gate)
            {
                reader.Staging?.Dispose();
                reader.Staging = null;
                if (--_readers > 0) return;
                Die();
                _output5?.Dispose();
                _output1.Dispose();
                _context.Dispose();
                _device.Dispose();
            }
            if (Live.GetValueOrDefault(_name) == this) Live.Remove(_name);
        }
    }

    /// <summary>Lets go of the duplication at once, so that a new one can be made. Under the gate.</summary>
    private void Die()
    {
        _dead = true;
        _view?.Dispose();
        _latest?.Dispose();
        _dup?.Dispose();
        (_view, _latest, _dup) = (null, null, null);
    }

    /// <summary>Takes what Windows has and says what is new for this reader. Under the gate.</summary>
    public (bool Image, bool Mouse) Poll(Reader reader, int timeoutMs)
    {
        if (_dead) throw new CaptureLostException("screen locked or changing");
        try { Take(reader.Image == _image && reader.Pointer == _pointer ? timeoutMs : 0); }
        catch (SharpGenException e)
        {
            Die();
            throw new CaptureLostException(CaptureErrors.Describe(e.HResult));
        }
        var news = (reader.Image != _image, reader.Pointer != _pointer);
        (reader.Image, reader.Pointer) = (_image, _pointer);
        return news;
    }

    private void Take(int timeoutMs)
    {
        _dup ??= Duplicate();
        var r = _dup.AcquireNextFrame((uint)timeoutMs, out var info, out var resource);
        if (r == Vortice.DXGI.ResultCode.WaitTimeout) return;
        r.CheckError();
        try
        {
            if (info.LastPresentTime != 0 && resource != null)
            {
                using var texture = resource.QueryInterface<ID3D11Texture2D>();
                Keep(texture);
                _image++;
            }
            TakePointer(info);
        }
        finally
        {
            resource?.Dispose();
            _dup?.ReleaseFrame();
        }
    }

    private IDXGIOutputDuplication Duplicate()
    {
        // DuplicateOutput1 with an 8-bit format keeps HDR desktops readable; it needs per-monitor DPI awareness,
        // so fall back to DuplicateOutput.
        if (_output5 != null)
        {
            try { return _output5.DuplicateOutput1(_device, [Format.B8G8R8A8_UNorm]); }
            catch (SharpGenException) { /* fall back */ }
        }
        return _output1.DuplicateOutput(_device);
    }

    private void Keep(ID3D11Texture2D texture)
    {
        var desc = texture.Description;
        if (desc.Format != Format.B8G8R8A8_UNorm)
        {
            Die();
            throw new CaptureLostException($"desktop format {desc.Format} not supported");
        }
        if (_latest == null || _w != desc.Width || _h != desc.Height)
        {
            _view?.Dispose();
            _latest?.Dispose();
            var levels = 1 + (uint)System.Numerics.BitOperations.Log2(Math.Max(desc.Width, desc.Height));
            _latest = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, desc.Width, desc.Height, 1, levels,
                BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.GenerateMips));
            _view = _device.CreateShaderResourceView(_latest, null);
            (_w, _h) = (desc.Width, desc.Height);
        }
        _context.CopySubresourceRegion(_latest, 0, 0, 0, 0, texture, 0, null);
    }

    private unsafe void TakePointer(OutduplFrameInfo info)
    {
        var m = Mouse;
        var news = false;
        if (info.LastMouseUpdateTime != 0)
        {
            m = (info.PointerPosition.Visible, info.PointerPosition.Position.X, info.PointerPosition.Position.Y, m.Shape);
            news = true;
        }
        if (info.PointerShapeBufferSize != 0 && _dup != null)
        {
            var buffer = new byte[info.PointerShapeBufferSize];
            fixed (byte* p = buffer)
                if (_dup.GetFramePointerShape((uint)buffer.Length, (nint)p, out _, out var shape).Success)
                {
                    m.Shape = new PointerShape((PointerShapeType)shape.Type, (int)shape.Width, (int)shape.Height, (int)shape.Pitch, shape.HotSpot.X, shape.HotSpot.Y, buffer);
                    news = true;
                }
        }
        Mouse = m;
        if (news) _pointer++;
    }

    /// <summary>The newest picture, halved <paramref name="level"/> times on the graphics card. Under the gate, after Poll said there is one.</summary>
    public void Read(Reader reader, int level, Pixels use, Span<byte> state)
    {
        if (_latest == null) return;
        try
        {
            var (w, h) = (Math.Max(1, _w >> level), Math.Max(1, _h >> level));
            if (reader.Staging == null || reader.W != w || reader.H != h)
            {
                reader.Staging?.Dispose();
                reader.Staging = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, w, h, 1, 1, BindFlags.None,
                    ResourceUsage.Staging, CpuAccessFlags.Read, 1, 0, ResourceOptionFlags.None));
                (reader.W, reader.H) = (w, h);
            }
            if (level > 0 && _smaller != _image) { _context.GenerateMips(_view!); _smaller = _image; }
            _context.CopySubresourceRegion(reader.Staging, 0, 0, 0, 0, _latest, (uint)level, null);
            var map = _context.Map(reader.Staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try { use(map.DataPointer, (int)map.RowPitch, (int)w, (int)h, state); }
            finally { _context.Unmap(reader.Staging, 0); }
        }
        catch (SharpGenException e)
        {
            Die();
            throw new CaptureLostException(CaptureErrors.Describe(e.HResult));
        }
    }
}
