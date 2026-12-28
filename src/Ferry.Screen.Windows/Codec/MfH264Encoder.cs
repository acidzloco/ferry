using Ferry.Screen.Host;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Ferry.Screen.Windows.Codec;

public enum EncoderChoice { Auto, SoftwareOnly }

/// <summary>
/// H.264 through Media Foundation: a hardware encoder (async MFT: NVENC, Quick Sync, AMF) when one works, otherwise
/// the Microsoft software encoder. Low latency, CBR, GOP = fps × 2, Main profile without B-frames. Not thread-safe:
/// one caller at a time.
/// </summary>
public sealed class MfH264Encoder : IDisposable
{
    private readonly int _w, _h, _fps;
    private readonly IMFTransform _mft;
    private readonly IMFActivate? _activate;
    private readonly IMFMediaEventGenerator? _events;
    private readonly Queue<EncodedFrame> _ready = new();
    private readonly SemaphoreSlim _needInput = new(0), _haveOutput = new(0), _drained = new(0);
    private Thread? _eventThread;
    private bool _forceKey;
    private int? _pendingBitrate;
    private byte[]? _sequenceHeader;

    /// <summary>How long Encode waits for the picture it just handed in (tests: 0 = a busy graphics card).</summary>
    internal int OutputWaitMs { get; set; }

    public MfH264Encoder(int width, int height, int fps, int bitrate, EncoderChoice choice = EncoderChoice.Auto)
        : this(width, height, fps, bitrate, choice, null) { }

    /// <param name="hardwareCandidates">Test seam: hardware encoders to try, in order.</param>
    internal MfH264Encoder(int width, int height, int fps, int bitrate, EncoderChoice choice,
        Func<IReadOnlyList<Func<IMFTransform>>>? hardwareCandidates)
    {
        Mf.Startup();
        (_w, _h, _fps) = (width, height, fps);
        OutputWaitMs = 1000 / fps + 5; // about one frame
        string? failure = null;

        if (choice == EncoderChoice.Auto)
        {
            var owned = hardwareCandidates == null ? Mf.Enumerate(Mf.CategoryVideoEncoder, Mf.EnumHardware | Mf.EnumSortAndFilter, Mf.FormatNv12, Mf.FormatH264) : null;
            var candidates = hardwareCandidates?.Invoke()
                ?? owned!.Select(a => (Func<IMFTransform>)(() => a.ActivateObject<IMFTransform>())).ToList();
            for (var i = 0; i < candidates.Count && !IsHardware; i++)
            {
                IMFTransform? t = null;
                try
                {
                    t = candidates[i]();
                    var events = Configure(t, bitrate, hardware: true);
                    (_mft, _events, IsHardware) = (t, events, true);
                    if (owned != null) { _activate = owned[i]; Description = $"hardware: {Mf.Name(owned[i])}"; }
                    else Description = "hardware";
                }
                catch (Exception e) when (e is SharpGenException or InvalidOperationException or InvalidCastException)
                {
                    failure = $"hardware encoder failed ({e.GetType().Name}: {e.Message.Split('\n')[0].Trim()})";
                    if (owned != null) { try { owned[i].ShutdownObject(); } catch (SharpGenException) { } }
                    t?.Dispose();
                }
            }
            if (owned != null)
                foreach (var a in owned.Where(a => a != _activate)) a.Dispose();
        }

        if (!IsHardware)
        {
            var soft = Mf.Enumerate(Mf.CategoryVideoEncoder, Mf.EnumSync | Mf.EnumSortAndFilter, Mf.FormatNv12, Mf.FormatH264);
            try
            {
                var ms = soft.FirstOrDefault(a => { try { return a.GetGUID(Mf.TransformClsid) == Mf.ClsidMsH264Encoder; } catch (SharpGenException) { return false; } })
                    ?? soft.FirstOrDefault()
                    ?? throw new InvalidOperationException("No H.264 encoder is installed (Media Feature Pack missing?).");
                _mft = ms.ActivateObject<IMFTransform>();
                Configure(_mft, bitrate, hardware: false);
                Description = "software: Microsoft H.264 encoder" + (failure != null ? $"; {failure}" : choice == EncoderChoice.SoftwareOnly ? "" : "; no hardware encoder found");
            }
            finally
            {
                foreach (var a in soft) a.Dispose();
            }
        }
        if (_events != null)
        {
            _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "Ferry H.264 encoder events" };
            _eventThread.Start();
        }
        _mft!.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
        _mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
    }

    /// <summary>Async (hardware) encoders talk through events: this thread blocks on them and wakes Encode.</summary>
    private void EventLoop()
    {
        while (true)
        {
            IMFMediaEvent ev;
            try { ev = _events!.GetEvent(0); }
            catch (SharpGenException) { return; } // MF_E_SHUTDOWN on Dispose
            using (ev)
            {
                switch ((int)ev.EventType)
                {
                    case 601: _needInput.Release(); break;  // METransformNeedInput
                    case 602: _haveOutput.Release(); break; // METransformHaveOutput
                    case 603: _drained.Release(); break;    // METransformDrainComplete
                }
            }
        }
    }

    /// <summary>True when the hardware has been found, set up and is in use.</summary>
    public bool IsHardware { get; }

    /// <summary>Which encoder is in use and, after a fallback, why (for the log and the host page).</summary>
    public string Description { get; } = "";

    /// <summary>Whether Windows lists a hardware H.264 encoder at all (it may still fail to start).</summary>
    public static bool HardwareAvailable
    {
        get
        {
            var list = Mf.Enumerate(Mf.CategoryVideoEncoder, Mf.EnumHardware | Mf.EnumSortAndFilter, Mf.FormatNv12, Mf.FormatH264);
            foreach (var a in list) a.Dispose();
            return list.Count > 0;
        }
    }

    private IMFMediaEventGenerator? Configure(IMFTransform t, int bitrate, bool hardware)
    {
        IMFMediaEventGenerator? events = null;
        using (var attrs = t.Attributes)
        {
            if (hardware)
            {
                if (MediaFactory.MFGetAttributeUInt32(attrs, Mf.TransformAsync, 0) == 0)
                    throw new InvalidOperationException("not an async transform");
                attrs.Set(Mf.TransformAsyncUnlock, 1u);
            }
            attrs.Set(Mf.LowLatency, 1u);
        }
        if (hardware) events = t.QueryInterface<IMFMediaEventGenerator>();

        Mf.SetCodecValue(t, Mf.LowLatency, 1, asBool: true);
        Mf.SetCodecValue(t, Mf.ApiRateControlMode, 0); // eAVEncCommonRateControlMode_CBR
        Mf.SetCodecValue(t, Mf.ApiMeanBitRate, (uint)bitrate);
        Mf.SetCodecValue(t, Mf.ApiGopSize, (uint)(_fps * 2));
        Mf.SetCodecValue(t, Mf.ApiBPictureCount, 0);

        using (var output = Mf.VideoType(Mf.FormatH264, _w, _h, _fps))
        {
            output.Set(Mf.AvgBitrate, (uint)bitrate);
            output.Set(Mf.Mpeg2Profile, 77u); // eAVEncH264VProfile_Main
            t.SetOutputType(0, output, 0);
        }
        using (var input = Mf.VideoType(Mf.FormatNv12, _w, _h, _fps))
        {
            input.Set(Mf.YuvMatrix, 1u);    // MFVideoTransferMatrix_BT709
            input.Set(Mf.NominalRange, 2u); // MFNominalRange_16_235
            t.SetInputType(0, input, 0);
        }
        try
        {
            using var current = t.GetOutputCurrentType(0);
            _sequenceHeader = current.GetBlob(Mf.SequenceHeader);
        }
        catch (SharpGenException) { /* in-band only */ }
        return events;
    }

    /// <summary>The next key frame will be an IDR.</summary>
    public void ForceKeyframe() => _forceKey = true;

    /// <summary>Changes the target bitrate from the next frame on.</summary>
    public void SetBitrate(int bps) => _pendingBitrate = bps;

    /// <summary>Encodes one NV12 picture. Returns the oldest finished frame, or null if none is ready yet (hardware
    /// encoders may run a frame behind, or drop a frame when busy).</summary>
    public EncodedFrame? Encode(ReadOnlySpan<byte> nv12, long ptsMs)
    {
        if (_pendingBitrate is { } rate)
        {
            _pendingBitrate = null;
            Mf.SetCodecValue(_mft, Mf.ApiMeanBitRate, (uint)rate);
        }
        if (_forceKey)
        {
            _forceKey = false;
            Mf.SetCodecValue(_mft, Mf.ApiForceKeyFrame, 1);
        }

        using var sample = Mf.Sample(nv12, ptsMs, 1000 / _fps);
        if (_events != null)
        {
            // A busy encoder drops this picture rather than stalling capture.
            if (WaitForInput(500))
            {
                _mft.ProcessInput(0, sample, 0);
                // Usually ready within a few ms; wait up to ~one frame so it goes out now, not a frame late.
                if (_ready.Count == 0 && _haveOutput.Wait(OutputWaitMs)) PullOne();
            }
            while (_haveOutput.Wait(0)) PullOne();
        }
        else
        {
            try { _mft.ProcessInput(0, sample, 0); }
            catch (SharpGenException e) when (e.HResult == Mf.NotAccepting)
            {
                PullSync();
                _mft.ProcessInput(0, sample, 0);
            }
            PullSync();
        }
        return _ready.Count > 0 ? _ready.Dequeue() : null;
    }

    /// <summary>Waits until the encoder asks for a picture, taking finished ones out meanwhile: it asks for nothing
    /// while one is waiting to be taken, so a picture that got ready late would otherwise cost the whole wait.</summary>
    private bool WaitForInput(int ms)
    {
        var until = Environment.TickCount64 + ms;
        while (true)
        {
            while (_haveOutput.Wait(0)) PullOne();
            if (_needInput.Wait(5)) return true;
            if (Environment.TickCount64 >= until) return false;
        }
    }

    /// <summary>Finishes every frame still inside the encoder.</summary>
    public IReadOnlyList<EncodedFrame> Drain()
    {
        _mft.ProcessMessage(TMessageType.MessageCommandDrain, 0);
        if (_events != null)
        {
            var deadline = DateTime.UtcNow.AddSeconds(1);
            while (!_drained.Wait(0) && DateTime.UtcNow < deadline)
                if (_haveOutput.Wait(10)) PullOne();
            while (_haveOutput.Wait(0)) PullOne();
        }
        else PullSync();
        var all = _ready.ToList();
        _ready.Clear();
        // After a drain the encoder waits for a new stream start (async ones send no NeedInput until then).
        _mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
        return all;
    }

    private void PullSync()
    {
        while (PullOne()) { }
    }

    private bool PullOne()
    {
        var info = _mft.GetOutputStreamInfo(0);
        var provides = (info.Flags & (Mf.ProvidesSamples | Mf.CanProvideSamples)) != 0;
        var buffer = new OutputDataBuffer { StreamID = 0, Sample = provides ? null! : Mf.EmptySample(Math.Max(info.Size, _w * _h * 2)) };
        var r = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref buffer, out _);
        try
        {
            if (r.Code == Mf.NeedMoreInput) return false;
            if (r.Code == Mf.StreamChange)
            {
                using var type = _mft.GetOutputAvailableType(0, 0);
                _mft.SetOutputType(0, type, 0);
                return true;
            }
            r.CheckError();
            if (buffer.Sample == null) return true;
            var data = Mf.Bytes(buffer.Sample);
            var nals = H264.NalTypes(data).ToList();
            var key = nals.Contains(H264.Idr);
            if (key && !nals.Contains(H264.Sps) && _sequenceHeader is { Length: > 0 } header)
                data = [.. header, .. data];
            _ready.Enqueue(new EncodedFrame(buffer.Sample.SampleTime / 10_000, key, data));
            return true;
        }
        finally
        {
            buffer.Sample?.Dispose();
            buffer.Events?.Dispose();
        }
    }

    private bool _disposed;

    /// <summary>A hardware encoder works on Windows' own threads. NVIDIA's goes on there after it was shut down, into a lock
    /// that is gone by then, and takes the whole program with it: so it finishes what it has first.</summary>
    private void Finish()
    {
        try
        {
            _mft.ProcessMessage(TMessageType.MessageCommandDrain, 0);
            var until = Environment.TickCount64 + 1000;
            while (!_drained.Wait(0) && Environment.TickCount64 < until)
                if (_haveOutput.Wait(5)) PullOne();
        }
        catch (SharpGenException) { /* it failed already: nothing is running */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndOfStream, 0); } catch (SharpGenException) { }
        if (_events != null) Finish();
        if (_eventThread != null)
        {
            // Shutting the transform down ends the blocked GetEvent with MF_E_SHUTDOWN.
            try
            {
                using var shutdown = _mft.QueryInterfaceOrNull<IMFShutdown>();
                shutdown?.Shutdown();
            }
            catch (SharpGenException) { }
            if (_activate != null) { try { _activate.ShutdownObject(); } catch (SharpGenException) { } }
            _eventThread.Join(TimeSpan.FromSeconds(2));
        }
        _events?.Dispose();
        _mft.Dispose();
        if (_activate != null)
        {
            try { _activate.ShutdownObject(); } catch (SharpGenException) { }
            _activate.Dispose();
        }
    }
}
