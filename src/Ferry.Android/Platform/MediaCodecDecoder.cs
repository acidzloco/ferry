using System.Diagnostics;
using Android.Media;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;
using Java.Nio;

namespace Ferry.Android.Platform;

/// <summary>
/// The host's H.264 through the phone's MediaCodec (low-latency mode). Input passes a KeyframeGate; the codec is configured
/// from the first keyframe's SPS/PPS and the SPS picture size, and made again when the SPS changes (new resolution).
/// Output is the codec's own YUV image, converted with the PC's BT.709 maths into one of 3 pooled BGRA buffers.
/// </summary>
public sealed unsafe class MediaCodecDecoder : IScreenDecoder
{
    private const string Mime = "video/avc";
    private const int TryAgainLater = -1; // MediaCodec.INFO_TRY_AGAIN_LATER; -2/-3 = format/buffers changed: keep draining
    private const int Yuv420Flexible = 0x7F420888; // MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible
    private static readonly TimeSpan OutputWait = TimeSpan.FromMilliseconds(50);

    private readonly KeyframeGate _gate = new();
    private readonly byte[]?[] _pool = new byte[3][];
    private readonly MediaCodec.BufferInfo _info = new();
    private MediaCodec? _codec;
    private byte[]? _sps;
    private (int W, int H) _size;
    private int _next, _failures;

    public DecodedFrame? Decode(EncodedFrame frame)
    {
        if (!_gate.Accept(frame)) return null;
        if (frame.Key && AnnexB.ParameterSets(frame.Data.Span) is { } ps && (_codec == null || !ps.Sps.AsSpan().SequenceEqual(_sps)))
        {
            if (AnnexB.PictureSize(ps.Sps) is not { } size) return Fail(); // a stream we can't size never shows a picture
            try { Create(ps.Sps, ps.Pps, size); }
            catch (Exception e) when (e is MediaCodec.CodecException or Java.Lang.Exception) { return Fail(); }
        }
        if (_codec is not { } codec) { _gate.Reset(); return null; }
        try
        {
            var input = codec.DequeueInputBuffer(20_000);
            if (input >= 0)
            {
                var buffer = codec.GetInputBuffer(input)!;
                buffer.Clear();
                if (buffer.Capacity() < frame.Data.Length)
                {
                    codec.QueueInputBuffer(input, 0, 0, 0, 0);
                    _gate.Reset();
                    return null;
                }
                buffer.Put(frame.Data.ToArray());
                codec.QueueInputBuffer(input, 0, frame.Data.Length, frame.PtsMs * 1000, 0);
            }
            var picture = Drain(codec);
            _failures = 0;
            return picture;
        }
        catch (Exception e) when (e is Java.Lang.Exception or ArgumentException or InvalidOperationException)
        {
            // Codec errors, any other Java runtime error, or an output picture that doesn't fit the SPS size.
            return Fail();
        }
    }

    private DecodedFrame? Drain(MediaCodec codec)
    {
        DecodedFrame? last = null;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var left = last != null ? 0 : Math.Max(0, (long)(OutputWait - clock.Elapsed).TotalMicroseconds);
            var index = codec.DequeueOutputBuffer(_info, left);
            if (index == TryAgainLater) return last;
            if (index < 0) continue; // output format / buffers changed
            try
            {
                if ((_info.Flags & MediaCodecBufferFlags.CodecConfig) == 0 && codec.GetOutputImage(index) is { } image)
                    using (image) last = Convert(image, _info.PresentationTimeUs / 1000);
            }
            finally
            {
                codec.ReleaseOutputBuffer(index, false);
            }
        }
    }

    private DecodedFrame Convert(Image image, long ptsMs)
    {
        var (w, h) = _size;
        var dst = _pool[_next] is { } b && b.Length == w * h * 4 ? b : _pool[_next] = new byte[w * h * 4];
        _next = (_next + 1) % _pool.Length;
        var planes = image.GetPlanes()!;
        var crop = image.CropRect;
        int left = crop?.Left ?? 0, top = crop?.Top ?? 0;
        var y = Plane(planes[0], top * planes[0].RowStride + left);
        var cOffset = (top / 2) * planes[1].RowStride + (left / 2) * planes[1].PixelStride;
        var u = Plane(planes[1], cOffset);
        var v = Plane(planes[2], (top / 2) * planes[2].RowStride + (left / 2) * planes[2].PixelStride);
        PixelSwizzle.Yuv420ToBgra(y, planes[0].RowStride, u, v, planes[1].RowStride, planes[1].PixelStride, dst, w, h);
        return new DecodedFrame(ptsMs, w, h, dst);
    }

    private static ReadOnlySpan<byte> Plane(Image.Plane plane, int offset)
    {
        var buffer = plane.Buffer!;
        var start = buffer.Position() + offset;
        var length = buffer.Limit() - start;
        if (length <= 0) return [];
        return new ReadOnlySpan<byte>((byte*)buffer.GetDirectBufferAddress() + start, length);
    }

    private void Create(byte[] sps, byte[] pps, (int W, int H) size)
    {
        Release();
        var format = MediaFormat.CreateVideoFormat(Mime, size.W, size.H);
        format.SetByteBuffer("csd-0", ByteBuffer.Wrap(sps));
        format.SetByteBuffer("csd-1", ByteBuffer.Wrap(pps));
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) format.SetInteger(MediaFormat.KeyLowLatency, 1);
        format.SetInteger(MediaFormat.KeyColorFormat, Yuv420Flexible);
        var codec = MediaCodec.CreateDecoderByType(Mime);
        try
        {
            codec.Configure(format, null, null, MediaCodecConfigFlags.None);
            codec.Start();
        }
        catch
        {
            codec.Release();
            throw;
        }
        (_codec, _sps, _size) = (codec, sps, size);
    }

    /// <summary>A codec error: wait for the next keyframe on a fresh codec; three in a row means this phone can't.</summary>
    private DecodedFrame? Fail()
    {
        Release();
        _gate.Reset();
        if (++_failures >= 3) throw new DecoderFailedException("This phone can't decode the host's video.");
        return null;
    }

    private void Release()
    {
        if (_codec is not { } codec) return;
        _codec = null;
        _sps = null;
        try { codec.Stop(); } catch (Java.Lang.IllegalStateException) { /* already broken */ }
        codec.Release();
    }

    public void Dispose() => Release();
}
