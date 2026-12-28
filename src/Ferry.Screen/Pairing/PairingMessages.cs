using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ferry.Core.Sites;

namespace Ferry.Screen.Pairing;

/// <summary>Why a pairing ended.</summary>
public enum PairingEnd { Paired, Failed, Denied, Busy, WrongCode, Expired, Cancelled, NoAnswer, OtherVersion }

public sealed class PairingException(PairingEnd reason, string message, Exception? inner = null) : Exception(message, inner)
{
    public PairingEnd Reason { get; } = reason;
}

/// <summary>An account made for the other device alone.</summary>
public sealed record FilesGrant(int Port, string User, string Password)
{
    public override string ToString() => $"FilesGrant {{ port {Port} }}";
}

public sealed record ScreenGrant(int Port);

/// <summary>What one device lets the other use, and where to find it (home and Tailscale addresses).</summary>
public sealed record PairingGrant(IReadOnlyList<string> Addresses, FilesGrant? Files, ScreenGrant? Screen, string? Fingerprint);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(PairHello), "hello")]
[JsonDerivedType(typeof(PairChallenge), "challenge")]
[JsonDerivedType(typeof(PairProof), "proof")]
[JsonDerivedType(typeof(PairHostProof), "hostproof")]
[JsonDerivedType(typeof(PairConfirm), "confirm")]
[JsonDerivedType(typeof(PairGrantMessage), "grant")]
[JsonDerivedType(typeof(PairDone), "done")]
[JsonDerivedType(typeof(PairEnd), "end")]
public abstract record PairMessage;

/// <param name="Commitment">Hash of the nonce the joiner reveals in <see cref="PairProof"/>.</param>
public sealed record PairHello(int Version, string Name, SiteKind Kind, byte[] PublicKey, byte[] Commitment) : PairMessage;
public sealed record PairChallenge(string Name, SiteKind Kind, byte[] PublicKey, byte[] Nonce) : PairMessage;
/// <param name="Token">From the QR code; null = compare the number instead.</param>
public sealed record PairProof(byte[] Nonce, byte[] Signature, byte[]? Token) : PairMessage;
public sealed record PairHostProof(byte[] Signature) : PairMessage;
/// <summary>The joiner's owner agreed (and, without a QR code, the number matched).</summary>
public sealed record PairConfirm : PairMessage;
public sealed record PairGrantMessage(PairingGrant Grant) : PairMessage;
public sealed record PairDone : PairMessage;
public sealed record PairEnd(PairingEnd Reason) : PairMessage;

/// <summary>u32 length (big-endian) | UTF-8 JSON. The length is checked before anything is read.</summary>
public static class PairingCodec
{
    public const int MaxBytes = 16 * 1024;
    private static readonly JsonSerializerOptions Json = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    public static async Task WriteAsync(Stream stream, PairMessage message, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length > MaxBytes) throw new PairingException(PairingEnd.Failed, "Pairing message too large.");
        var all = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(all, (uint)body.Length);
        body.CopyTo(all, 4);
        await stream.WriteAsync(all, ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>Reads the one message that may come next. The other side ending the pairing throws with its reason.</summary>
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct) where T : PairMessage
    {
        PairMessage? message;
        try
        {
            var prefix = new byte[4];
            await stream.ReadExactlyAsync(prefix, ct);
            var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
            if (length > MaxBytes) throw new PairingException(PairingEnd.Failed, "Pairing message too large.");
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, ct);
            message = JsonSerializer.Deserialize<PairMessage>(body, Json);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or IOException)
        {
            throw new PairingException(PairingEnd.Failed, "The other device ended the pairing.", e);
        }
        return message switch
        {
            T expected => expected,
            PairEnd end => throw new PairingException(end.Reason == PairingEnd.Paired ? PairingEnd.Failed : end.Reason, "The other device ended the pairing."),
            _ => throw new PairingException(PairingEnd.Failed, "Unexpected pairing message."),
        };
    }
}
