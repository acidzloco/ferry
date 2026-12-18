using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Viewer;
using Ferry.Screen.Windows.Codec;

namespace Ferry.Screen.Tests;

/// <summary>The picture size the phone's MediaCodec is configured with, read from the host's SPS.</summary>
public class PictureSizeTests
{
    private static byte[] Sps(int width, int height)
    {
        var bgra = new byte[width * height * 4];
        var nv12 = TestPattern.Nv12Of(bgra, width, height);
        using var enc = new MfH264Encoder(width, height, 30, 2_000_000, EncoderChoice.SoftwareOnly);
        var stream = new MemoryStream();
        for (var i = 0; i < 3; i++)
            if (enc.Encode(nv12, i * 33L) is { } f) stream.Write(f.Data.Span);
        foreach (var f in enc.Drain()) stream.Write(f.Data.Span);
        return AnnexB.ParameterSets(stream.ToArray())!.Value.Sps;
    }

    [Fact]
    public void The_check_clip_is_320_by_240()
    {
        var sps = AnnexB.ParameterSets(CheckClip.Make())!.Value.Sps;
        Assert.Equal((320, 240), AnnexB.PictureSize(sps));
    }

    [Theory]
    [InlineData(1920, 1080)] // coded 1088, cropped
    [InlineData(1366, 768)]  // width not a multiple of 16, cropped
    [InlineData(1280, 720)]
    public void Host_encoder_sizes_come_back_exactly(int width, int height) =>
        Assert.Equal((width, height), AnnexB.PictureSize(Sps(width, height)));

    [Fact]
    public void A_damaged_sps_gives_null_not_an_exception()
    {
        var sps = AnnexB.ParameterSets(CheckClip.Make())!.Value.Sps;
        Assert.Null(AnnexB.PictureSize([]));
        Assert.Null(AnnexB.PictureSize(sps[..4]));
        Assert.Null(AnnexB.PictureSize([0x67, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]));
        Assert.Equal((320, 240), AnnexB.PictureSize(sps[4..])); // without the start code too
        Assert.Null(AnnexB.PictureSize([.. sps[..4], 0x68, .. sps[5..]])); // a PPS header, not an SPS
    }
}
