using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ferry.Screen.Protocol;

/// <summary>
/// Wire format: u8 type | u32 headerLen | header (UTF-8 JSON) | u32 payloadLen | payload (big-endian lengths).
/// Lengths are checked against the limits before anything is allocated or read.
/// </summary>
public static class ScreenCodec
{
    /// <summary>Unknown fields are skipped (explicitly): that is what lets newer peers add fields like Hello.Features.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip };
    private static JsonSerializerOptions Json => JsonOptions;

    public static async ValueTask WriteAsync(Stream stream, ScreenMessage message, CancellationToken ct)
    {
        var header = JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), Json);
        if (header.Length > ScreenProtocol.MaxHeaderBytes) throw new ScreenProtocolException("Message header too large.");
        var payload = message switch { Frame f => f.Data, Audio a => a.Data, _ => ReadOnlyMemory<byte>.Empty };
        if (payload.Length > ScreenProtocol.MaxFrameBytes) throw new ScreenProtocolException("Frame too large.");
        if (message is Audio && payload.Length > ScreenProtocol.MaxAudioBytes) throw new ScreenProtocolException("Audio packet too large.");
        var prefix = new byte[9 + header.Length];
        prefix[0] = (byte)message.Type;
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(1), (uint)header.Length);
        header.CopyTo(prefix, 5);
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(5 + header.Length), (uint)payload.Length);
        await stream.WriteAsync(prefix, ct);
        if (!payload.IsEmpty) await stream.WriteAsync(payload, ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>The message types a reader is willing to take (anything else is refused before it is read).</summary>
    public static IReadOnlySet<MessageType> Accept(params MessageType[] types) => new HashSet<MessageType>(types);

    public static async ValueTask<ScreenMessage> ReadAsync(Stream stream, CancellationToken ct, IReadOnlySet<MessageType>? accept = null)
    {
        var small = new byte[5];
        await stream.ReadExactlyAsync(small.AsMemory(0, 1), ct);
        var type = (MessageType)small[0];
        var target = TargetType(type) ?? throw new ScreenProtocolException($"Unknown message type {small[0]}.");
        // Refused before its lengths are read: a peer can't make us allocate for a message it may not send.
        if (accept != null && !accept.Contains(type)) throw new ScreenProtocolException($"Unexpected {type} message.");
        await stream.ReadExactlyAsync(small.AsMemory(1, 4), ct);
        var headerLen = BinaryPrimitives.ReadUInt32BigEndian(small.AsSpan(1));
        if (headerLen > ScreenProtocol.MaxHeaderBytes) throw new ScreenProtocolException("Message header too large.");
        var header = new byte[headerLen];
        await stream.ReadExactlyAsync(header, ct);
        await stream.ReadExactlyAsync(small.AsMemory(0, 4), ct);
        var payloadLen = BinaryPrimitives.ReadUInt32BigEndian(small);
        if (type is not (MessageType.Frame or MessageType.Audio) && payloadLen != 0) throw new ScreenProtocolException("Unexpected payload.");
        if (payloadLen > ScreenProtocol.MaxFrameBytes) throw new ScreenProtocolException("Frame too large.");
        if (type == MessageType.Audio && payloadLen > ScreenProtocol.MaxAudioBytes) throw new ScreenProtocolException("Audio packet too large.");

        ScreenMessage message;
        try
        {
            message = (ScreenMessage?)JsonSerializer.Deserialize(header, target, Json)
                ?? throw new ScreenProtocolException("Empty message header.");
        }
        catch (JsonException e) { throw new ScreenProtocolException("Malformed message header.", e); }

        if (message is Hello h && h.Version != ScreenProtocol.Version)
            throw new ScreenProtocolException($"Unsupported protocol version {h.Version} (this Ferry speaks {ScreenProtocol.Version}).");
        if (message is Frame frame)
        {
            var data = new byte[payloadLen];
            await stream.ReadExactlyAsync(data, ct);
            message = frame with { Data = data };
        }
        else if (message is Audio audio)
        {
            var data = new byte[payloadLen];
            await stream.ReadExactlyAsync(data, ct);
            message = audio with { Data = data };
        }
        return message;
    }

    private static Type? TargetType(MessageType t) => t switch
    {
        MessageType.Hello => typeof(Hello),
        MessageType.AuthChallenge => typeof(AuthChallenge),
        MessageType.AuthResponse => typeof(AuthResponse),
        MessageType.AuthResult => typeof(AuthResult),
        MessageType.Waiting => typeof(Waiting),
        MessageType.VideoConfig => typeof(VideoConfig),
        MessageType.Frame => typeof(Frame),
        MessageType.RequestKeyframe => typeof(RequestKeyframe),
        MessageType.Ack => typeof(Ack),
        MessageType.Bye => typeof(Bye),
        MessageType.Paused => typeof(Paused),
        MessageType.AudioState => typeof(AudioState),
        MessageType.Audio => typeof(Audio),
        MessageType.MonitorList => typeof(MonitorList),
        MessageType.SelectMonitor => typeof(SelectMonitor),
        MessageType.ControlState => typeof(ControlState),
        MessageType.Pointer => typeof(Pointer),
        MessageType.Key => typeof(Key),
        MessageType.ReleaseAll => typeof(ReleaseAll),
        _ => null,
    };
}
