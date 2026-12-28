namespace Ferry.Screen.Windows.Capture;

/// <summary>One capture of the monitors in scope, written into a shared picture at an offset.</summary>
public interface IDuplicationSet : IDisposable
{
    CaptureLayout Layout { get; }

    /// <summary>Copies new desktop images into <paramref name="canvas"/> (unchanged monitors keep their pixels) and
    /// updates <paramref name="pointer"/>. Returns false when nothing changed. Throws CaptureLostException.</summary>
    bool Acquire(Span<byte> canvas, int canvasW, int canvasH, int stride, int offX, int offY, int timeoutMs, PointerState pointer);
}

/// <summary>Pictures of the screen at a fixed size (the capture, or a fake in tests).</summary>
public interface IFrameProvider : IDisposable
{
    int Width { get; }
    int Height { get; }

    /// <summary>The current picture, or null while the screen can't be captured.</summary>
    CapturedFrame? Next(TimeSpan timeout);

    /// <summary>Raised once each time capture becomes unavailable, with a short reason.</summary>
    event Action<string>? Unavailable;

    /// <summary>True when a captured app window has closed on the host (triggers fallback to All monitors).</summary>
    bool IsClosed => false;
}
