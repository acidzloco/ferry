using System.Buffers.Binary;
using System.Text;
using Ferry.Core.Sites;
using Ferry.Screen.Pairing;

namespace Ferry.Screen.Tests.Pairing;

public class PairingCodecTests
{
    private static CancellationToken Ct => CancellationToken.None;

    private static MemoryStream Raw(string json, int? length = null)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var all = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(all, (uint)(length ?? body.Length));
        body.CopyTo(all, 4);
        return new MemoryStream(all);
    }

    [Fact]
    public async Task Round_trips()
    {
        var s = new MemoryStream();
        await PairingCodec.WriteAsync(s, new PairHello(1, "Pixel", SiteKind.Phone, [1, 2], [3]), Ct);
        s.Position = 0;
        var hello = await PairingCodec.ReadAsync<PairHello>(s, Ct);
        Assert.Equal(("Pixel", SiteKind.Phone), (hello.Name, hello.Kind));
        Assert.Equal([1, 2], hello.PublicKey);
    }

    [Fact]
    public async Task The_other_side_ending_it_gives_its_reason()
    {
        var s = new MemoryStream();
        await PairingCodec.WriteAsync(s, new PairEnd(PairingEnd.Busy), Ct);
        s.Position = 0;
        var e = await Assert.ThrowsAsync<PairingException>(() => PairingCodec.ReadAsync<PairHello>(s, Ct));
        Assert.Equal(PairingEnd.Busy, e.Reason);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("nonsense")]
    [InlineData("{\"type\":\"done\"}")]
    [InlineData("{\"type\":\"other\"}")]
    public async Task Anything_unexpected_is_an_error(string json) =>
        Assert.Equal(PairingEnd.Failed, (await Assert.ThrowsAsync<PairingException>(() => PairingCodec.ReadAsync<PairHello>(Raw(json), Ct))).Reason);

    [Theory]
    [InlineData(PairingCodec.MaxBytes + 1)]
    [InlineData(int.MaxValue)]
    [InlineData(500)]
    public async Task Oversized_or_cut_short_is_an_error(int length) =>
        await Assert.ThrowsAsync<PairingException>(() => PairingCodec.ReadAsync<PairHello>(Raw("{}", length), Ct));
}
