using Ferry.Screen.Host;
using Ferry.Screen.Viewer;
using Ferry.Screen.Windows.Capture;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Ferry.Screen.Windows.Codec;

/// <summary>
/// The Microsoft H.264 decoder (software, low-latency: one picture out per frame in). Follows resolution changes
/// in the stream and crops the decoder's padding (e.g. 1088 → 1080). Bad data is skipped, never thrown.
/// </summary>
public sealed class MfH264Decoder : IScreenDecoder
{
    private readonly IMFTransform _mft;
    private int _width, _height, _stride, _planeHeight, _outSize;
    private bool _typed;

    public MfH264Decoder()
    {
        var found = Mf.Enumerate(Mf.CategoryVideoDecoder, Mf.EnumSync | Mf.EnumSortAndFilter, Mf.FormatH264, Mf.FormatNv12);
        try
        {
            var ms = found.FirstOrDefault(a => { try { return a.GetGUID(Mf.TransformClsid) == Mf.ClsidMsH264Decoder; } catch (SharpGenException) { return false; } })
                ?? found.FirstOrDefault()
                ?? throw new InvalidOperationException("No H.264 decoder is installed (Media Feature Pack missing?).");
            _mft = ms.ActivateObject<IMFTransform>();
        }
        finally
        {
            foreach (var a in found) a.Dispose();
        }
        using (var attrs = _mft.Attributes) attrs.Set(Mf.LowLatency, 1u);
        using (var input = MediaFactory.MFCreateMediaType())
        {
            input.Set(Mf.MajorType, Mf.MediaTypeVideo);
            input.Set(Mf.Subtype, Mf.FormatH264);
            _mft.SetInputType(0, input, 0);
        }
        PickOutputType();
        _mft.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
        _mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
    }

    private void PickOutputType()
    {
        for (var i = 0; ; i++)
        {
            IMFMediaType type;
            try { type = _mft.GetOutputAvailableType(0, i); }
            catch (SharpGenException) { throw new InvalidOperationException("The H.264 decoder offers no NV12 output."); }
            using (type)
            {
                if (type.GetGUID(Mf.Subtype) != Mf.FormatNv12) continue;
                _mft.SetOutputType(0, type, 0);
                break;
            }
        }
        using var current = _mft.GetOutputCurrentType(0);
        MediaFactory.MFGetAttributeSize(current, Mf.FrameSize, out var fw, out var fh);
        _planeHeight = (int)fh;
        _stride = (int)MediaFactory.MFGetAttributeUInt32(current, Mf.DefaultStride, fw);
        if (_stride <= 0) _stride = (int)fw;
        (_width, _height) = ((int)fw, (int)fh);
        try
        {
            var area = current.GetBlob(Mf.MinimumDisplayAperture); // MFVideoArea: MFOffset x, MFOffset y, SIZE
            if (area.Length >= 16)
            {
                var cx = BitConverter.ToInt32(area, 8);
                var cy = BitConverter.ToInt32(area, 12);
                if (cx > 0 && cy > 0 && cx <= fw && cy <= fh) (_width, _height) = (cx, cy);
            }
        }
        catch (SharpGenException) { /* no aperture: full frame */ }
        _outSize = Math.Max(_mft.GetOutputStreamInfo(0).Size, _stride * _planeHeight * 3 / 2);
        _typed = true;
    }

    public DecodedFrame? Decode(EncodedFrame frame)
    {
        using var sample = Mf.Sample(frame.Data.Span, frame.PtsMs, 0);
        try
        {
            try { _mft.ProcessInput(0, sample, 0); }
            catch (SharpGenException e) when (e.HResult == Mf.NotAccepting)
            {
                Pull();
                _mft.ProcessInput(0, sample, 0);
            }
            return Pull();
        }
        catch (SharpGenException)
        {
            // Unusable data: start clean, the next key frame recovers the picture.
            try { _mft.ProcessMessage(TMessageType.MessageCommandFlush, 0); } catch (SharpGenException) { }
            return null;
        }
    }

    private DecodedFrame? Pull()
    {
        DecodedFrame? last = null;
        while (true)
        {
            var buffer = new OutputDataBuffer { StreamID = 0, Sample = Mf.EmptySample(_outSize) };
            try
            {
                var r = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref buffer, out _);
                if (r.Code == Mf.NeedMoreInput) return last;
                if (r.Code == Mf.StreamChange) { PickOutputType(); continue; }
                r.CheckError();
                if (!_typed) continue;
                if (Picture(buffer.Sample) is not { } bgra) continue;
                last = new DecodedFrame(buffer.Sample.SampleTime / 10_000, _width, _height, bgra);
            }
            finally
            {
                buffer.Sample?.Dispose();
                buffer.Events?.Dispose();
            }
        }
    }

    /// <summary>The picture in screen colours, read straight from the decoder's own memory; null when it is cut short.</summary>
    private unsafe byte[]? Picture(IMFSample sample)
    {
        using var memory = sample.ConvertToContiguousBuffer();
        memory.Lock(out var p, out _, out var length);
        try
        {
            if (length < _stride * _planeHeight * 3 / 2) return null;
            var bgra = GC.AllocateUninitializedArray<byte>(_width * _height * 4); // every byte is written below
            Nv12.ToBgra(new ReadOnlySpan<byte>((void*)p, length), _width, _height, _stride, _planeHeight, bgra);
            return bgra;
        }
        finally { memory.Unlock(); }
    }

    public void Dispose() => _mft.Dispose();
}
