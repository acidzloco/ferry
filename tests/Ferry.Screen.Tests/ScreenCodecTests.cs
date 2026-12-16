using System.Buffers.Binary;
using System.Text;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Tests;

public class ScreenCodecTests
{
    private static async Task<ScreenMessage> RoundTrip(ScreenMessage m)
    {
        var ms = new MemoryStream();
        await ScreenCodec.WriteAsync(ms, m, CancellationToken.None);
        ms.Position = 0;
        var back = await ScreenCodec.ReadAsync(ms, CancellationToken.None);
        Assert.Equal(ms.Length, ms.Position); // nothing left over
        return back;
    }

    public static TheoryData<ScreenMessage> Messages() =>
    [
        new Hello(ScreenProtocol.Version, "Laptop", [1, 2, 3]),
        new AuthChallenge(new byte[32], ["key", "password", "code"]),
        new AuthResponse("password", "ali", "rahsia", null),
        new AuthResponse("key", null, null, [9, 9]),
        new AuthResult(false, "denied"),
        new Waiting(),
        new VideoConfig("h264", 1920, 1080, 20, 4_000_000),
        new RequestKeyframe(),
        new Ack(1234),
        new Bye("busy"),
        new Paused(true),
        new Hello(ScreenProtocol.Version, "Laptop", [1, 2, 3]) { Features = [ScreenProtocol.FeaturePaused] },
    ];

    [Fact]
    public async Task A_hello_from_ferry_0_5_without_features_still_reads()
    {
        var json = """{"Version":1,"DeviceName":"Old","DevicePublicKey":"AQID"}"""u8.ToArray();
        var h = Assert.IsType<Hello>(await ScreenCodec.ReadAsync(Raw((byte)MessageType.Hello, (uint)json.Length, json), CancellationToken.None));
        Assert.Equal("Old", h.DeviceName);
        Assert.Null(h.Features);
    }

    [Theory, MemberData(nameof(Messages))]
    public async Task Every_control_message_round_trips(ScreenMessage m)
    {
        var back = await RoundTrip(m);
        Assert.Equal(m.GetType(), back.GetType());
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(m, m.GetType()), System.Text.Json.JsonSerializer.Serialize(back, back.GetType()));
    }

    [Fact]
    public async Task Frame_round_trips_with_its_payload()
    {
        var data = Enumerable.Range(0, 100_000).Select(i => (byte)i).ToArray();
        var back = Assert.IsType<Frame>(await RoundTrip(new Frame(42, true, data)));
        Assert.Equal(42, back.PtsMs);
        Assert.True(back.Key);
        Assert.Equal(data, back.Data.ToArray());
    }

    private static MemoryStream Raw(byte type, uint headerLen, byte[] header, uint payloadLen = 0, byte[]? payload = null)
    {
        var ms = new MemoryStream();
        ms.WriteByte(type);
        Span<byte> n = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(n, headerLen); ms.Write(n);
        ms.Write(header);
        BinaryPrimitives.WriteUInt32BigEndian(n, payloadLen); ms.Write(n);
        if (payload != null) ms.Write(payload);
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public async Task Oversize_header_is_refused_before_reading_it()
    {
        // Claims 64 KB + 1 of header but supplies 10 bytes: must fail on the length, not hang or allocate.
        var ms = Raw((byte)MessageType.Hello, 64 * 1024 + 1, new byte[10]);
        await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(ms, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Oversize_frame_is_refused_before_reading_it()
    {
        var header = Encoding.UTF8.GetBytes("{\"PtsMs\":1,\"Key\":true}");
        var ms = Raw((byte)MessageType.Frame, (uint)header.Length, header, 8 * 1024 * 1024 + 1);
        await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(ms, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Control_message_with_a_payload_is_refused()
    {
        var header = Encoding.UTF8.GetBytes("{\"PtsMs\":1}");
        var ms = Raw((byte)MessageType.Ack, (uint)header.Length, header, 5, new byte[5]);
        await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(ms, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Truncated_stream_ends_quickly()
    {
        var ms = new MemoryStream();
        await ScreenCodec.WriteAsync(ms, new VideoConfig("h264", 1, 1, 1, 1), CancellationToken.None);
        var cut = new MemoryStream(ms.ToArray()[..(int)(ms.Length - 3)]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => ScreenCodec.ReadAsync(cut, CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Unknown_type_is_refused() =>
        await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(Raw(200, 2, "{}"u8.ToArray()), CancellationToken.None).AsTask());

    [Fact]
    public async Task Bad_json_is_refused() =>
        await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(Raw((byte)MessageType.Ack, 3, "{{{"u8.ToArray()), CancellationToken.None).AsTask());

    [Fact]
    public async Task Hello_from_another_protocol_version_is_refused()
    {
        var ms = new MemoryStream();
        await ScreenCodec.WriteAsync(ms, new Hello(ScreenProtocol.Version + 1, "x", []), CancellationToken.None);
        ms.Position = 0;
        var e = await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(ms, CancellationToken.None).AsTask());
        Assert.Contains("version", e.Message);
    }

    [Fact]
    public async Task A_message_type_the_reader_does_not_accept_is_refused_before_anything_is_allocated()
    {
        // A "Frame" announcing an 8 MB payload, sent where only Hello is allowed (a peer before login).
        var prefix = new byte[9];
        prefix[0] = (byte)MessageType.Frame;
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(1), 0);
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(5), 8 * 1024 * 1024);
        var ms = new MemoryStream(prefix);
        var e = await Assert.ThrowsAsync<ScreenProtocolException>(() =>
            ScreenCodec.ReadAsync(ms, CancellationToken.None, ScreenCodec.Accept(MessageType.Hello)).AsTask());
        Assert.Contains("Frame", e.Message);
        Assert.Equal(1, ms.Position); // only the type byte was read
    }

    [Fact]
    public async Task Audio_round_trips_with_its_payload()
    {
        var data = new byte[300];
        new Random(7).NextBytes(data);
        var a = Assert.IsType<Audio>(await RoundTrip(new Audio(1234, data)));
        Assert.Equal(1234, a.PtsMs);
        Assert.Equal(data, a.Data.ToArray());
    }

    [Fact]
    public async Task AudioState_round_trips()
    {
        var s = Assert.IsType<AudioState>(await RoundTrip(new AudioState(false)));
        Assert.Equal(new AudioState(false, "opus", 48000, 2, 20), s);
    }

    [Fact]
    public async Task Audio_payload_over_4_KiB_is_refused_before_allocating()
    {
        var json = """{"PtsMs":1}"""u8.ToArray();
        var ms = Raw((byte)MessageType.Audio, (uint)json.Length, json, ScreenProtocol.MaxAudioBytes + 1u);
        var e = await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(ms, CancellationToken.None).AsTask());
        Assert.Equal("Audio packet too large.", e.Message);
        Assert.Equal(ms.Length, ms.Position); // stopped at the length: no payload bytes were there to read, none were asked for
    }

    [Fact]
    public async Task Writing_an_oversized_audio_packet_is_refused()
    {
        await Assert.ThrowsAsync<ScreenProtocolException>(() =>
            ScreenCodec.WriteAsync(new MemoryStream(), new Audio(1, new byte[ScreenProtocol.MaxAudioBytes + 1]), CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Payload_on_a_non_payload_message_is_refused()
    {
        var json = """{"On":true}"""u8.ToArray();
        var ms = Raw((byte)MessageType.AudioState, (uint)json.Length, json, 1, [0]);
        var e = await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(ms, CancellationToken.None).AsTask());
        Assert.Equal("Unexpected payload.", e.Message);
    }

    [Fact]
    public async Task Unknown_json_fields_are_skipped()
    {
        var json = """{"Version":1,"DeviceName":"New","DevicePublicKey":"AQID","Features":["paused","audio"],"x":1}"""u8.ToArray();
        var h = Assert.IsType<Hello>(await ScreenCodec.ReadAsync(Raw((byte)MessageType.Hello, (uint)json.Length, json), CancellationToken.None));
        Assert.Equal(["paused", "audio"], h.Features!);
        Assert.Equal(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip, ScreenCodec.JsonOptions.UnmappedMemberHandling);
    }
}
