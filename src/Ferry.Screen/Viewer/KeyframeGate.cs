using Ferry.Screen.Host;

namespace Ferry.Screen.Viewer;

/// <summary>Keeps a platform decoder fed only with frames it can use: nothing until a frame with an IDR, and again after
/// <see cref="Reset"/> (new video size, decoder error).</summary>
public sealed class KeyframeGate
{
    public bool NeedsKeyframe { get; private set; } = true;

    public bool Accept(EncodedFrame f)
    {
        if (NeedsKeyframe && !AnnexB.HasIdr(f.Data.Span)) return false;
        NeedsKeyframe = false;
        return true;
    }

    public void Reset() => NeedsKeyframe = true;
}
