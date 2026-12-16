namespace Ferry.Screen.Windows.Capture;

/// <summary>One capture of the monitors in scope, written into a shared picture at an offset.</summary>
public interface IDuplicationSet : IDisposable
{
    CaptureLayout Layout { get; }

    /// <summary>Copies new desktop images into <paramref name="canvas"/> (unchanged monitors keep their pixels) and
    /// updates <paramref name="pointer"/>. Returns false when nothing changed. Throws CaptureLostException.</summary>
    bool Acquire(Span<byte> canvas, int canvasW, int canvasH, int stride, int offX, int offY, int timeoutMs, PointerState pointer);
}
