using System.Buffers.Binary;
using System.Text.Json;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Tests;

/// <summary>Remote screen v2 messages: monitor picker and input control (all header-only, feature-flagged).</summary>
public class ScreenCodecV2Tests
{
    private static async Task<ScreenMessage> RoundTrip(ScreenMessage m)
    {
        var ms = new MemoryStream();
        await ScreenCodec.WriteAsync(ms, m, CancellationToken.None);
        ms.Position = 0;
        var back = await ScreenCodec.ReadAsync(ms, CancellationToken.None);
        Assert.Equal(ms.Length, ms.Position);
        return back;
    }

    public static TheoryData<ScreenMessage> Messages() =>
    [
        new MonitorList([new MonitorEntry(0, "Monitor 1 — 1920×1080 (main)", 1920, 1080, true), new MonitorEntry(1, "Monitor 2 — 2560×1440", 2560, 1440, false)], -1, true),
        new MonitorList([], 0, false),
        new SelectMonitor(1),
        new SelectMonitor(-1),
        new ControlState(true, null),
        new ControlState(false, "stopped by host"),
        new Pointer(PointerAction.Move, 65535, 0, MouseButton.Left, 0),
        new Pointer(PointerAction.Down, 100, 200, MouseButton.Right, 0),
        new Pointer(PointerAction.Wheel, 1, 2, MouseButton.Left, -120),
        new Key(0x25, 0, true, true),
        new Key(0x41, 0x1E, false, false),
        new ReleaseAll(),
    ];

    [Theory, MemberData(nameof(Messages))]
    public async Task Every_v2_message_round_trips(ScreenMessage m)
    {
        var back = await RoundTrip(m);
        Assert.Equal(m.GetType(), back.GetType());
        Assert.Equal(JsonSerializer.Serialize(m, m.GetType()), JsonSerializer.Serialize(back, back.GetType()));
    }

    [Fact]
    public void New_types_keep_the_old_numbers_and_come_after_them()
    {
        Assert.Equal(13, (byte)MessageType.Audio);
        Assert.Equal(14, (byte)MessageType.MonitorList);
        Assert.Equal(15, (byte)MessageType.SelectMonitor);
        Assert.Equal(16, (byte)MessageType.ControlState);
        Assert.Equal(17, (byte)MessageType.Pointer);
        Assert.Equal(18, (byte)MessageType.Key);
        Assert.Equal(19, (byte)MessageType.ReleaseAll);
    }

    [Fact]
    public void Feature_names_are_fixed_and_the_version_is_unchanged()
    {
        Assert.Equal("monitors", ScreenProtocol.FeatureMonitors);
        Assert.Equal("control", ScreenProtocol.FeatureControl);
        Assert.Equal(1, ScreenProtocol.Version);
    }

    [Theory]
    [InlineData(MessageType.MonitorList)]
    [InlineData(MessageType.SelectMonitor)]
    [InlineData(MessageType.ControlState)]
    [InlineData(MessageType.Pointer)]
    [InlineData(MessageType.Key)]
    [InlineData(MessageType.ReleaseAll)]
    public async Task A_payload_on_a_v2_message_is_refused(MessageType type)
    {
        var header = "{}"u8.ToArray();
        await Assert.ThrowsAsync<ScreenProtocolException>(() =>
            ScreenCodec.ReadAsync(Raw((byte)type, header, payloadLen: 4), CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task A_reader_that_does_not_accept_input_refuses_it_before_reading_its_length()
    {
        var accept = ScreenCodec.Accept(MessageType.Ack, MessageType.RequestKeyframe, MessageType.Bye);
        // Only the type byte is present: the refusal must not wait for (or allocate) the rest.
        var ms = new MemoryStream([(byte)MessageType.Key]);
        var e = await Assert.ThrowsAsync<ScreenProtocolException>(() => ScreenCodec.ReadAsync(ms, CancellationToken.None, accept).AsTask());
        Assert.Contains("Key", e.Message);
    }

    [Fact]
    public async Task An_old_viewer_reading_a_monitor_list_skips_unknown_fields_but_new_ones_survive()
    {
        // A future host may add fields: the reader skips them (same rule that made Hello.Features possible).
        var json = """{"Monitors":[{"Index":0,"Name":"M1","Width":1,"Height":1,"Primary":true,"Hz":60}],"Selected":0,"CanChoose":true,"Extra":1}"""u8.ToArray();
        var list = Assert.IsType<MonitorList>(await ScreenCodec.ReadAsync(Raw((byte)MessageType.MonitorList, json), CancellationToken.None));
        Assert.Single(list.Monitors);
        Assert.True(list.CanChoose);
    }

    private static MemoryStream Raw(byte type, byte[] header, uint payloadLen = 0)
    {
        var ms = new MemoryStream();
        ms.WriteByte(type);
        var len = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)header.Length);
        ms.Write(len);
        ms.Write(header);
        BinaryPrimitives.WriteUInt32BigEndian(len, payloadLen);
        ms.Write(len);
        ms.Write(new byte[payloadLen]);
        ms.Position = 0;
        return ms;
    }
}
