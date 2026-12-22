using System.Security.Cryptography;
using System.Text;

namespace Ferry.Screen.Auth;

/// <summary>ADR 0001: DeviceId = BASE32( SHA-256( SPKI DER ) ) — RFC 4648 base32, upper case, no padding (52 chars).
/// It identifies a device; it never authenticates (the signature over nonce ‖ host fingerprint does that).</summary>
public static class DeviceId
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>The canonical DeviceId of a P-256 public key in SubjectPublicKeyInfo DER (the bytes
    /// <c>ECDsa.ExportSubjectPublicKeyInfo()</c> returns and the Keystore sends).</summary>
    public static string Of(byte[] spkiDer) => Encode(SHA256.HashData(spkiDer));

    /// <summary>The first 8 characters: for a label or a log line only, never compared or stored as the key.</summary>
    public static string Short(string deviceId) => deviceId.Length <= 8 ? deviceId : deviceId[..8];

    internal static string Encode(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 0x1F]);
                bits -= 5;
            }
        }
        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 0x1F]);
        return sb.ToString();
    }
}
