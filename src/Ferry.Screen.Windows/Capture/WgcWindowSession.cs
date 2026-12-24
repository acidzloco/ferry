using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Ferry.Screen.Windows.Capture;

/// <summary>
/// Per-window capture using <c>Windows.Graphics.Capture</c> (<c>IGraphicsCaptureItemInterop::CreateForWindow</c>)
/// over direct WinRT COM interop + Vortice D3D11. Overlapping windows on the host never bleed into the stream,
/// dynamic resizes recreate the frame pool cleanly, and the WGC <c>Closed</c> event fires immediately when the app exits.
/// </summary>
internal sealed unsafe class WgcWindowSession : IDisposable
{
    private const int PixelFormatBgra8 = 87; // DirectXPixelFormat.B8G8R8A8UIntNormalized

    private static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidFramePoolStatics2 = new("589B103F-6BBC-5DF5-A991-02E28B3B66D5");
    private static readonly Guid IidDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IidClosable = new("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");
    private static readonly Guid IidId3d11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly Guid IidClosedHandler = new("E9C610C0-A68C-5BD9-8021-8589346EEDE8");

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeInt32 { public int Width; public int Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HStringHeader { private fixed byte _reserved[24]; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClosedHandlerCom
    {
        public nint Vtbl;
        public int RefCount;
        public nint TargetHandle; // GCHandle to WgcWindowSession
    }

    private static readonly nint ClosedVtbl = AllocClosedVtbl();

    private readonly ID3D11Device _d3dDevice;
    private readonly ID3D11DeviceContext _d3dContext;
    private readonly nint _winrtDevice;
    private readonly nint _item;
    private readonly nint _framePool;
    private readonly nint _session;
    private long _closedToken;
    private ClosedHandlerCom* _closedHandler;
    private GCHandle _selfHandle;
    private ID3D11Texture2D? _staging;
    private int _poolWidth, _poolHeight;
    private volatile bool _closed;
    private bool _disposed;

    public bool IsClosed => _closed;
    public int CurrentWidth => _poolWidth;
    public int CurrentHeight => _poolHeight;

    public event Action? Closed;

    private WgcWindowSession(ID3D11Device d3dDevice, ID3D11DeviceContext d3dContext, nint winrtDevice,
        nint item, nint framePool, nint session, int width, int height)
    {
        _d3dDevice = d3dDevice;
        _d3dContext = d3dContext;
        _winrtDevice = winrtDevice;
        _item = item;
        _framePool = framePool;
        _session = session;
        _poolWidth = width;
        _poolHeight = height;
    }

    public static WgcWindowSession? TryCreate(long hwndValue)
    {
        var hwnd = new nint(hwndValue);
        if (hwnd == 0) return null;

        ID3D11Device? d3dDevice = null;
        ID3D11DeviceContext? d3dContext = null;
        nint winrtDevice = 0, item = 0, framePool = 0, session = 0;
        WgcWindowSession? result = null;
        try
        {
            var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
            if (D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out d3dDevice, out d3dContext).Failure
                || d3dDevice == null || d3dContext == null)
                return null;

            using var dxgiDevice = d3dDevice.QueryInterface<IDXGIDevice>();
            var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out winrtDevice);
            if (hr < 0 || winrtDevice == 0) return null;

            item = CreateItemForWindow(hwnd);
            if (item == 0) return null;

            var size = GetItemSize(item);
            if (size.Width <= 0 || size.Height <= 0) return null;

            framePool = CreateFreeThreadedFramePool(winrtDevice, size);
            if (framePool == 0) return null;

            session = CreateCaptureSession(framePool, item);
            if (session == 0) return null;

            result = new WgcWindowSession(d3dDevice, d3dContext, winrtDevice, item, framePool, session, size.Width, size.Height);
            result._selfHandle = GCHandle.Alloc(result);
            result._closedHandler = (ClosedHandlerCom*)NativeMemory.AllocZeroed((nuint)sizeof(ClosedHandlerCom));
            result._closedHandler->Vtbl = ClosedVtbl;
            result._closedHandler->RefCount = 1;
            result._closedHandler->TargetHandle = GCHandle.ToIntPtr(result._selfHandle);

            // Wire WGC IGraphicsCaptureItem.Closed (slot 8) before starting capture so we never miss a close event.
            long closedToken = 0;
            var addClosed = (delegate* unmanaged[Stdcall]<nint, nint, long*, int>)GetVtblSlot(item, 8);
            if (addClosed(item, (nint)result._closedHandler, &closedToken) >= 0)
                result._closedToken = closedToken;

            var startCapture = (delegate* unmanaged[Stdcall]<nint, int>)GetVtblSlot(session, 6);
            if (startCapture(session) < 0)
            {
                result.Dispose();
                return null;
            }
            return result;
        }
        catch (Exception)
        {
            if (result != null)
            {
                result.Dispose();
                return null;
            }
            ReleaseCom(session);
            CloseAndRelease(framePool);
            ReleaseCom(item);
            ReleaseCom(winrtDevice);
            d3dContext?.Dispose();
            d3dDevice?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Drains to the newest WGC frame (if any) and copies its BGRA pixels into <paramref name="bgra"/>.
    /// Returns true if a new frame was copied; handles dynamic resize by recreating the frame pool.
    /// </summary>
    public bool TryCopyLatestFrame(ref byte[] bgra, out int width, out int height)
    {
        width = _poolWidth;
        height = _poolHeight;
        if (_disposed || _closed) return false;

        nint latest = 0;
        var tryGet = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetVtblSlot(_framePool, 7);
        while (true)
        {
            nint next = 0;
            var hr = tryGet(_framePool, &next);
            if (hr < 0 || next == 0) break;
            if (latest != 0) CloseAndRelease(latest);
            latest = next;
        }
        if (latest == 0) return false;

        try
        {
            SizeInt32 contentSize;
            var getContentSize = (delegate* unmanaged[Stdcall]<nint, SizeInt32*, int>)GetVtblSlot(latest, 8);
            if (getContentSize(latest, &contentSize) < 0 || contentSize.Width <= 0 || contentSize.Height <= 0)
                return false;

            // Recreate frame pool if the user resized the captured window.
            if (contentSize.Width != _poolWidth || contentSize.Height != _poolHeight)
            {
                var recreate = (delegate* unmanaged[Stdcall]<nint, nint, int, int, SizeInt32, int>)GetVtblSlot(_framePool, 6);
                if (recreate(_framePool, _winrtDevice, PixelFormatBgra8, 2, contentSize) >= 0)
                {
                    _poolWidth = contentSize.Width;
                    _poolHeight = contentSize.Height;
                }
            }

            nint surface = 0;
            var getSurface = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetVtblSlot(latest, 6);
            if (getSurface(latest, &surface) < 0 || surface == 0) return false;
            try
            {
                var access = QueryInterface(surface, IidDirect3DDxgiInterfaceAccess);
                if (access == 0) return false;
                try
                {
                    var iidTex = IidId3d11Texture2D;
                    nint texPtr = 0;
                    var getInterface = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtblSlot(access, 3);
                    if (getInterface(access, &iidTex, &texPtr) < 0 || texPtr == 0) return false;
                    using var tex = new ID3D11Texture2D(texPtr);
                    var desc = tex.Description;
                    var cw = Math.Min(contentSize.Width, (int)desc.Width);
                    var ch = Math.Min(contentSize.Height, (int)desc.Height);
                    if (cw <= 0 || ch <= 0) return false;

                    EnsureStaging((int)desc.Width, (int)desc.Height);
                    _d3dContext.CopyResource(_staging!, tex);
                    var mapped = _d3dContext.Map(_staging!, 0, MapMode.Read);
                    try
                    {
                        var needed = cw * ch * 4;
                        if (bgra.Length < needed) bgra = new byte[needed];
                        var rowBytes = cw * 4;
                        for (var y = 0; y < ch; y++)
                        {
                            var srcRow = (byte*)mapped.DataPointer + y * mapped.RowPitch;
                            fixed (byte* dstBase = bgra)
                                Buffer.MemoryCopy(srcRow, dstBase + y * rowBytes, rowBytes, rowBytes);
                        }
                        width = cw;
                        height = ch;
                        return true;
                    }
                    finally
                    {
                        _d3dContext.Unmap(_staging!, 0);
                    }
                }
                finally
                {
                    ReleaseCom(access);
                }
            }
            finally
            {
                ReleaseCom(surface);
            }
        }
        finally
        {
            CloseAndRelease(latest);
        }
    }

    private void EnsureStaging(int w, int h)
    {
        if (_staging != null && _staging.Description.Width == w && _staging.Description.Height == h) return;
        _staging?.Dispose();
        _staging = _d3dDevice.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
        });
    }

    private void OnClosed()
    {
        _closed = true;
        Closed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _closed = true;
        if (_closedToken != 0 && _item != 0)
        {
            try
            {
                var rem = (delegate* unmanaged[Stdcall]<nint, long, int>)GetVtblSlot(_item, 9);
                rem(_item, _closedToken);
            }
            catch { /* best effort */ }
        }
        CloseAndRelease(_session);
        CloseAndRelease(_framePool);
        ReleaseCom(_item);
        ReleaseCom(_winrtDevice);
        if (_closedHandler != null)
        {
            _closedHandler->TargetHandle = 0;
            ReleaseCom((nint)_closedHandler);
        }
        if (_selfHandle.IsAllocated) _selfHandle.Free();
        _staging?.Dispose();
        _staging = null;
        _d3dContext.Dispose();
        _d3dDevice.Dispose();
    }

    // ---- WinRT COM helpers ----

    private static nint CreateItemForWindow(nint hwnd)
    {
        var factory = GetActivationFactory("Windows.Graphics.Capture.GraphicsCaptureItem", IidGraphicsCaptureItemInterop);
        if (factory == 0) return 0;
        try
        {
            var iid = IidGraphicsCaptureItem;
            nint item = 0;
            var createForWindow = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)GetVtblSlot(factory, 3);
            return createForWindow(factory, hwnd, &iid, &item) >= 0 ? item : 0;
        }
        finally
        {
            ReleaseCom(factory);
        }
    }

    private static SizeInt32 GetItemSize(nint item)
    {
        SizeInt32 size;
        var getSize = (delegate* unmanaged[Stdcall]<nint, SizeInt32*, int>)GetVtblSlot(item, 7);
        return getSize(item, &size) >= 0 ? size : default;
    }

    private static nint CreateFreeThreadedFramePool(nint winrtDevice, SizeInt32 size)
    {
        var factory = GetActivationFactory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", IidFramePoolStatics2);
        if (factory == 0) return 0;
        try
        {
            nint pool = 0;
            var create = (delegate* unmanaged[Stdcall]<nint, nint, int, int, SizeInt32, nint*, int>)GetVtblSlot(factory, 6);
            return create(factory, winrtDevice, PixelFormatBgra8, 2, size, &pool) >= 0 ? pool : 0;
        }
        finally
        {
            ReleaseCom(factory);
        }
    }

    private static nint CreateCaptureSession(nint framePool, nint item)
    {
        nint session = 0;
        var create = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)GetVtblSlot(framePool, 10);
        return create(framePool, item, &session) >= 0 ? session : 0;
    }

    private static nint GetActivationFactory(string className, Guid iid)
    {
        fixed (char* ptr = className)
        {
            HStringHeader header;
            if (WindowsCreateStringReference(ptr, (uint)className.Length, &header, out var hstr) < 0) return 0;
            return RoGetActivationFactory(hstr, ref iid, out var factory) >= 0 ? factory : 0;
        }
    }

    private static nint GetVtblSlot(nint comObj, int index) => (*(nint**)comObj)[index];

    private static nint QueryInterface(nint comObj, Guid iid)
    {
        if (comObj == 0) return 0;
        nint result = 0;
        var qi = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtblSlot(comObj, 0);
        return qi(comObj, &iid, &result) >= 0 ? result : 0;
    }

    private static void ReleaseCom(nint comObj)
    {
        if (comObj == 0) return;
        var rel = (delegate* unmanaged[Stdcall]<nint, uint>)GetVtblSlot(comObj, 2);
        rel(comObj);
    }

    private static void CloseAndRelease(nint comObj)
    {
        if (comObj == 0) return;
        var closable = QueryInterface(comObj, IidClosable);
        if (closable != 0)
        {
            try
            {
                var close = (delegate* unmanaged[Stdcall]<nint, int>)GetVtblSlot(closable, 6);
                close(closable);
            }
            finally
            {
                ReleaseCom(closable);
            }
        }
        ReleaseCom(comObj);
    }

    private static nint AllocClosedVtbl()
    {
        var vtbl = (nint*)NativeMemory.Alloc((nuint)(4 * sizeof(nint)));
        vtbl[0] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&ClosedQueryInterface;
        vtbl[1] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&ClosedAddRef;
        vtbl[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&ClosedRelease;
        vtbl[3] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, int>)&ClosedInvoke;
        return (nint)vtbl;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ClosedQueryInterface(nint self, Guid* riid, nint* ppv)
    {
        var g = *riid;
        if (g == IidClosedHandler || g == Guid.Empty || g == new Guid("00000000-0000-0000-C000-000000000046") || g == new Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"))
        {
            *ppv = self;
            Interlocked.Increment(ref ((ClosedHandlerCom*)self)->RefCount);
            return 0;
        }
        *ppv = 0;
        return unchecked((int)0x80004002); // E_NOINTERFACE
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ClosedAddRef(nint self)
    {
        var obj = (ClosedHandlerCom*)self;
        return (uint)Interlocked.Increment(ref obj->RefCount);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ClosedRelease(nint self)
    {
        var obj = (ClosedHandlerCom*)self;
        var count = Interlocked.Decrement(ref obj->RefCount);
        if (count == 0) NativeMemory.Free(obj);
        return (uint)Math.Max(0, count);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ClosedInvoke(nint self, nint sender, nint args)
    {
        var obj = (ClosedHandlerCom*)self;
        var ptr = obj->TargetHandle;
        if (ptr != 0)
        {
            try
            {
                if (GCHandle.FromIntPtr(ptr).Target is WgcWindowSession session)
                    session.OnClosed();
            }
            catch { /* never throw across COM boundary */ }
        }
        return 0;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [DllImport("api-ms-win-core-winrt-l1-1-0.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", ExactSpelling = true)]
    private static extern int WindowsCreateStringReference(char* sourceString, uint length, HStringHeader* hstringHeader, out nint hstring);
}
