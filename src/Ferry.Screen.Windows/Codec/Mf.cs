using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Ferry.Screen.Windows.Codec;

/// <summary>Media Foundation plumbing shared by the encoder and decoder. GUIDs are from the Windows SDK headers
/// (mfapi.h, mftransform.h, codecapi.h, wmcodecdsp.h).</summary>
internal static unsafe class Mf
{
    public static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid FormatH264 = new("34363248-0000-0010-8000-00AA00389B71"); // FCC('H264')
    public static readonly Guid FormatNv12 = new("3231564E-0000-0010-8000-00AA00389B71"); // FCC('NV12')
    public static readonly Guid CategoryVideoEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    public static readonly Guid CategoryVideoDecoder = new("d6c02d4b-6833-45b4-971a-05a4b04bab91");
    public static readonly Guid ClsidMsH264Encoder = new("6ca50344-051a-4ded-9779-a43305165e35");
    public static readonly Guid ClsidMsH264Decoder = new("62CE7E72-4C71-4d20-B15D-452831A87D9D");

    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad3b9b6");
    public static readonly Guid Mpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    public static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    public static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MinimumDisplayAperture = new("d7388766-18fe-48c6-a177-ee894867c8c4");
    public static readonly Guid SequenceHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    public static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee"); // MF_LOW_LATENCY = CODECAPI_AVLowLatencyMode
    public static readonly Guid TransformAsync = new("f81a699a-649a-497d-8c73-29f8fed6ad7a");
    public static readonly Guid TransformAsyncUnlock = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    public static readonly Guid TransformClsid = new("6821c42b-65a4-4e82-99bc-9a88205ecd0c");
    public static readonly Guid FriendlyName = new("314ffbae-5b41-4c95-9c19-4e7d586face3");

    public static readonly Guid ApiRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid ApiMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid ApiGopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid ApiBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid ApiForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    private static readonly Guid IidCodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    public const uint EnumSync = 0x1, EnumAsync = 0x2, EnumHardware = 0x4, EnumSortAndFilter = 0x40;
    public const int NeedMoreInput = unchecked((int)0xC00D6D72); // MF_E_TRANSFORM_NEED_MORE_INPUT
    public const int StreamChange = unchecked((int)0xC00D6D61);  // MF_E_TRANSFORM_STREAM_CHANGE
    public const int NotAccepting = unchecked((int)0xC00D36B5);  // MF_E_NOTACCEPTING
    public const int ProvidesSamples = 0x100, CanProvideSamples = 0x200; // MFT_OUTPUT_STREAM_*

    private static readonly Lazy<bool> Started = new(() =>
    {
        MediaFactory.MFStartup(true).CheckError();
        return true;
    });

    public static void Startup() => _ = Started.Value;

    public static IMFMediaType VideoType(Guid subtype, int w, int h, int fps)
    {
        var t = MediaFactory.MFCreateMediaType();
        t.Set(MajorType, MediaTypeVideo);
        t.Set(Subtype, subtype);
        MediaFactory.MFSetAttributeSize(t, FrameSize, (uint)w, (uint)h);
        MediaFactory.MFSetAttributeRatio(t, FrameRate, (uint)fps, 1);
        MediaFactory.MFSetAttributeRatio(t, PixelAspectRatio, 1, 1);
        t.Set(InterlaceMode, 2u); // progressive
        return t;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public uint UInt;
        [FieldOffset(8)] public short Bool;
    }

    /// <summary>ICodecAPI::SetValue with a VT_UI4 (or VT_BOOL) value. Returns false if the codec refused or lacks ICodecAPI.</summary>
    public static bool SetCodecValue(ComObject transform, Guid api, uint value, bool asBool = false)
    {
        if (Marshal.QueryInterface(transform.NativePointer, in IidCodecApi, out var codec) < 0 || codec == 0) return false;
        try
        {
            var v = asBool ? new Variant { Vt = 11, Bool = (short)(value != 0 ? -1 : 0) } : new Variant { Vt = 19, UInt = value };
            var setValue = (delegate* unmanaged[Stdcall]<nint, Guid*, Variant*, int>)(*(nint**)codec)[9]; // ICodecAPI::SetValue
            return setValue(codec, &api, &v) >= 0;
        }
        finally
        {
            Marshal.Release(codec);
        }
    }

    public static IMFSample Sample(ReadOnlySpan<byte> data, long ptsMs, long durationMs)
    {
        var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out var p, out _, out _);
        data.CopyTo(new Span<byte>((void*)p, data.Length));
        buffer.Unlock();
        buffer.CurrentLength = data.Length;
        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        buffer.Dispose();
        sample.SampleTime = ptsMs * 10_000;
        sample.SampleDuration = durationMs * 10_000;
        return sample;
    }

    public static IMFSample EmptySample(int size)
    {
        var buffer = MediaFactory.MFCreateMemoryBuffer(size);
        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        buffer.Dispose();
        return sample;
    }

    public static byte[] Bytes(IMFSample sample)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var p, out _, out var length);
        try { return new ReadOnlySpan<byte>((void*)p, length).ToArray(); }
        finally { buffer.Unlock(); }
    }

    /// <summary>Transforms of a category for the given formats; the caller disposes the activates.</summary>
    public static List<IMFActivate> Enumerate(Guid category, uint flags, Guid inSubtype, Guid outSubtype)
    {
        Startup();
        var list = new List<IMFActivate>();
        // Not disposed: the collection releases its activates on Dispose; the caller owns (and disposes) them.
        var found = MediaFactory.MFTEnumEx(category, flags,
            new RegisterTypeInfo { GuidMajorType = MediaTypeVideo, GuidSubtype = inSubtype },
            new RegisterTypeInfo { GuidMajorType = MediaTypeVideo, GuidSubtype = outSubtype });
        foreach (var a in found) list.Add(a);
        return list;
    }

    public static string Name(IMFActivate a)
    {
        try { return a.GetString(FriendlyName); } catch (SharpGenException) { return "unknown"; }
    }
}
