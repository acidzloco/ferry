using System.Runtime.InteropServices;
using Ferry.Screen.Host;

namespace Ferry.Screen.Windows.Capture;

/// <summary>
/// Captures a single desktop app window (HWND) via <see cref="WgcWindowSession"/> (<c>Windows.Graphics.Capture</c>,
/// <c>CreateForWindow</c>) with an automatic <c>PrintWindow(PW_RENDERFULLCONTENT)</c> fallback so overlapping windows
/// on the host never bleed into the stream. Dynamic window resizes fit cleanly into the fixed even-dimension canvas,
/// and window closure sets <see cref="IsClosed"/> so <see cref="ScreenServer"/> falls back to All monitors.
/// </summary>
public sealed class WindowCapture : IFrameProvider
{
    private const uint PW_CLIENTONLY = 0x00000001;
    private const uint PW_RENDERFULLCONTENT = 0x00000002;

    private readonly long _hwnd;
    private readonly Func<bool> _onUserDesktop;
    private readonly byte[] _canvas;
    private byte[] _raw = [];
    private WgcWindowSession? _wgc;
    private bool _hasFrame;
    private volatile bool _closed;
    private bool _unavailableSent;

    public WindowCapture(ScreenScope scope, int maxLongEdge = 1920)
        : this(scope, maxLongEdge, null) { }

    internal WindowCapture(ScreenScope scope, int maxLongEdge, Func<bool>? onUserDesktop)
    {
        if (scope.WindowHandle is not { } hwnd || hwnd <= 0)
            throw new ArgumentException("WindowCapture requires a valid WindowHandle.", nameof(scope));
        _hwnd = hwnd;
        _onUserDesktop = onUserDesktop ?? new SecureScreenCheck().UserDesktopShowing;

        if (!WindowEnumerator.TryGetWindowClientArea(hwnd, out var area))
            throw new InvalidOperationException($"Window 0x{hwnd:X} is no longer available.");

        var (w, h) = FitEven(area.Width, area.Height, maxLongEdge);
        Width = w;
        Height = h;
        _canvas = new byte[Width * Height * 4];

        _wgc = WgcWindowSession.TryCreate(hwnd);
        if (_wgc != null) _wgc.Closed += OnWgcClosed;
    }

    public int Width { get; }
    public int Height { get; }
    public bool IsClosed => _closed || (_wgc?.IsClosed == true) || !WindowEnumerator.IsWindowAlive(_hwnd);

    public event Action<string>? Unavailable;

    public CapturedFrame? Next(TimeSpan timeout)
    {
        if (IsClosed)
        {
            _closed = true;
            NotifyUnavailable("the captured window closed");
            return null;
        }
        if (!_onUserDesktop())
        {
            NotifyUnavailable("the screen is locked or a secure screen is showing");
            return null;
        }
        if (WindowEnumerator.IsWindowMinimized(_hwnd))
        {
            // Keep returning the last captured picture if we had one, or null while minimized.
            return _hasFrame ? new CapturedFrame(_canvas, Width, Height) : null;
        }

        if (_wgc != null)
        {
            if (_wgc.TryCopyLatestFrame(ref _raw, out var fw, out var fh))
            {
                ComposeIntoCanvas(_raw, fw, fh);
                _hasFrame = true;
                _unavailableSent = false;
            }
            if (_wgc.IsClosed)
            {
                _closed = true;
                NotifyUnavailable("the captured window closed");
                return null;
            }
            if (_hasFrame) return new CapturedFrame(_canvas, Width, Height);
            // WGC may take one frame after StartCapture: fall through once to PrintWindow so viewer gets instant picture.
        }

        if (CapturePrintWindow(ref _raw, out var pw, out var ph))
        {
            ComposeIntoCanvas(_raw, pw, ph);
            _hasFrame = true;
            _unavailableSent = false;
            return new CapturedFrame(_canvas, Width, Height);
        }

        return _hasFrame ? new CapturedFrame(_canvas, Width, Height) : null;
    }

    private void ComposeIntoCanvas(byte[] src, int srcW, int srcH)
    {
        if (srcW <= 0 || srcH <= 0) return;
        Array.Clear(_canvas);
        var scale = Math.Min((double)Width / srcW, (double)Height / srcH);
        var outW = Math.Max(2, (int)Math.Round(srcW * scale));
        var outH = Math.Max(2, (int)Math.Round(srcH * scale));
        var dx = (Width - outW) / 2;
        var dy = (Height - outH) / 2;
        FrameComposer.Blit(src, srcW, srcH, srcW * 4, _canvas, Width, Height, Width * 4, dx, dy, outW, outH, ScreenRotation.Identity);
    }

    /// <summary>Computes even H.264 encoder dimensions fitting within <paramref name="maxLongEdge"/>.</summary>
    internal static (int Width, int Height) FitEven(int srcW, int srcH, int maxLongEdge)
    {
        var scale = Math.Min(1.0, (double)maxLongEdge / Math.Max(1, Math.Max(srcW, srcH)));
        var w = Math.Max(64, ((int)Math.Round(srcW * scale)) & ~1);
        var h = Math.Max(64, ((int)Math.Round(srcH * scale)) & ~1);
        return (w, h);
    }

    private bool CapturePrintWindow(ref byte[] bgra, out int width, out int height)
    {
        width = height = 0;
        if (!WindowEnumerator.TryGetWindowClientArea(_hwnd, out var area)) return false;
        width = area.Width;
        height = area.Height;
        var hwnd = new nint(_hwnd);
        var screenDc = GetDC(0);
        if (screenDc == 0) return false;
        var memDc = CreateCompatibleDC(screenDc);
        if (memDc == 0) { ReleaseDC(0, screenDc); return false; }

        var bmi = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFO>(),
            biWidth = width,
            biHeight = -height, // top-down BGRA
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
        };
        var dib = CreateDIBSection(memDc, ref bmi, 0, out var bits, 0, 0);
        if (dib == 0 || bits == 0)
        {
            DeleteDC(memDc);
            ReleaseDC(0, screenDc);
            return false;
        }

        var old = SelectObject(memDc, dib);
        try
        {
            var ok = PrintWindow(hwnd, memDc, PW_CLIENTONLY | PW_RENDERFULLCONTENT)
                || PrintWindow(hwnd, memDc, PW_RENDERFULLCONTENT);
            if (!ok) return false;
            var bytes = width * height * 4;
            if (bgra.Length < bytes) bgra = new byte[bytes];
            Marshal.Copy(bits, bgra, 0, bytes);
            // Force opaque alpha (GDI leaves alpha byte 0 on some controls).
            for (var i = 3; i < bytes; i += 4) bgra[i] = 255;
            return true;
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(dib);
            DeleteDC(memDc);
            ReleaseDC(0, screenDc);
        }
    }

    private void OnWgcClosed()
    {
        _closed = true;
        NotifyUnavailable("the captured window closed");
    }

    private void NotifyUnavailable(string reason)
    {
        if (_unavailableSent) return;
        _unavailableSent = true;
        Unavailable?.Invoke(reason);
    }

    public void Dispose()
    {
        _closed = true;
        if (_wgc != null)
        {
            _wgc.Closed -= OnWgcClosed;
            _wgc.Dispose();
            _wgc = null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);
}
