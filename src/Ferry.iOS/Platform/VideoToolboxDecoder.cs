using System.Buffers.Binary;
using CoreMedia;
using CoreVideo;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;
using VideoToolbox;

namespace Ferry.iOS.Platform;

/// <summary>The host's H.264 through VideoToolbox. Input passes a KeyframeGate; the session is made from the first
/// keyframe's SPS/PPS and again when the SPS changes (new resolution). Output is BGRA in one of 3 pooled buffers.</summary>
public sealed unsafe class VideoToolboxDecoder : IScreenDecoder
{
    private readonly KeyframeGate _gate = new();
    private readonly byte[]?[] _pool = new byte[3][];
    private VTDecompressionSession? _session;
    private CMVideoFormatDescription? _format;
    private byte[]? _sps;
    private DecodedFrame? _picture;
    private long _pts;
    private bool _broken;
    private int _next, _failures;

    /// <summary>What VideoToolbox said last (self test).</summary>
    internal string Said { get; private set; } = "nothing";
    // The planes as decoded; Ferry's own BT.709 maths makes BGRA of them. VideoToolbox guesses the colours of small pictures.
    private const CVPixelFormatType Format = CVPixelFormatType.CV420YpCbCr8BiPlanarVideoRange;

    public DecodedFrame? Decode(EncodedFrame frame)
    {
        if (!_gate.Accept(frame)) return null;
        if (frame.Key && AnnexB.ParameterSets(frame.Data.Span) is { } ps && (_session == null || !ps.Sps.AsSpan().SequenceEqual(_sps))
            && !Create(ps.Sps, ps.Pps)) return Fail(Said);
        if (_session is not { } session || _format is not { } format) { _gate.Reset(); return null; }
        var data = LengthPrefixed(frame.Data.Span);
        if (data.Length == 0) return null;
        _picture = null;
        _broken = false;
        _pts = frame.PtsMs;
        // Not FromMemoryBlock(byte[]): it leaves the memory unallocated, and VideoToolbox then reads "bad data".
        using var block = CMBlockBuffer.FromMemoryBlock(IntPtr.Zero, (nuint)data.Length, null, 0, (nuint)data.Length, CMBlockBufferFlags.AssureMemoryNow, out var blockError);
        if (blockError != CMBlockBufferError.None || block == null) return Fail("block " + blockError);
        if (block.ReplaceDataBytes(data, 0) is var copied and not CMBlockBufferError.None) return Fail("copy " + copied);
        using var sample = CMSampleBuffer.CreateReady(block, format, 1, null, [(nuint)data.Length], out var sampleError);
        if (sampleError != CMSampleBufferError.None || sample == null) return Fail("sample " + sampleError);
        var status = session.DecodeFrame(sample, 0, IntPtr.Zero, out var info);
        if (status != VTStatus.Ok) return Fail($"decode {status} ({(int)status}) {info}");
        session.WaitForAsynchronousFrames(); // OnPicture has run
        if (_broken) return Fail(Said);
        _failures = 0;
        return _picture;
    }

    private bool Create(byte[] sps, byte[] pps)
    {
        Release();
        // VideoToolbox wants the parameter sets without their 4-byte start codes.
        _format = CMVideoFormatDescription.FromH264ParameterSets([sps[4..], pps[4..]], 4, out var error);
        if (error != CMFormatDescriptionError.None || _format == null) { Said = "format " + error; return false; }
        _session = VTDecompressionSession.Create(OnPicture, _format, null, new CVPixelBufferAttributes { PixelFormatType = Format });
        if (_session == null) Said = "no session";
        _sps = sps;
        return _session != null;
    }

    private void OnPicture(IntPtr source, VTStatus status, VTDecodeInfoFlags flags, CVImageBuffer? buffer, CMTime pts, CMTime duration)
    {
        if (status != VTStatus.Ok) { Said = $"picture {status} ({(int)status}) {flags}"; _broken = true; return; }
        if (buffer is not CVPixelBuffer pixels) { Said = $"picture without pixels ({buffer?.GetType().Name ?? "none"}) {flags}"; return; }
        Said = $"picture {pixels.Width}x{pixels.Height} {pixels.PixelFormatType}";
        if (pixels.PixelFormatType != Format) return;
        if (pixels.Lock(CVPixelBufferLock.ReadOnly) != CVReturn.Success) { Said = "pixels locked"; return; }
        try
        {
            int w = (int)pixels.Width, h = (int)pixels.Height;
            var dst = _pool[_next] is { } b && b.Length == w * h * 4 ? b : _pool[_next] = new byte[w * h * 4];
            _next = (_next + 1) % _pool.Length;
            int yStride = (int)pixels.GetBytesPerRowOfPlane(0), cStride = (int)pixels.GetBytesPerRowOfPlane(1);
            var y = new ReadOnlySpan<byte>((void*)pixels.GetBaseAddress(0), yStride * h);
            var c = new ReadOnlySpan<byte>((void*)pixels.GetBaseAddress(1), cStride * (int)pixels.GetHeightOfPlane(1));
            PixelSwizzle.Yuv420ToBgra(y, yStride, c, c[1..], cStride, 2, dst, w, h);
            _picture = new DecodedFrame(_pts, w, h, dst);
        }
        catch (ArgumentException) { Said = "planes too small"; _broken = true; } // nothing may escape into VideoToolbox
        finally { pixels.Unlock(CVPixelBufferLock.ReadOnly); }
    }

    /// <summary>The frame's slices, each after its length instead of a start code.</summary>
    private static byte[] LengthPrefixed(ReadOnlySpan<byte> annexB)
    {
        var units = AnnexB.Units(annexB).Where(u => u.Type is AnnexB.Slice or AnnexB.Idr).ToList();
        var result = new byte[units.Sum(u => u.Length + 4)];
        var at = 0;
        foreach (var (_, offset, length) in units)
        {
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(at), length);
            annexB.Slice(offset, length).CopyTo(result.AsSpan(at + 4));
            at += length + 4;
        }
        return result;
    }

    /// <summary>Wait for the next keyframe on a fresh session; three in a row means this phone can't.</summary>
    private DecodedFrame? Fail(string said)
    {
        Said = said;
        Release();
        _gate.Reset();
        if (++_failures >= 3) throw new DecoderFailedException("This phone can't decode the host's video.");
        return null;
    }

    private void Release()
    {
        _session?.Dispose();
        _session = null;
        _format?.Dispose();
        _format = null;
        _sps = null;
    }

    public void Dispose() => Release();
}
