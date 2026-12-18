using System.Formats.Asn1;
using System.Security.Cryptography;

namespace Ferry.Screen.Auth;

/// <summary>ECDSA signature forms. Java/Android signers return DER (SEQUENCE of two INTEGERs); the host verifies the
/// fixed-size r ‖ s form (.NET's default).</summary>
public static class EcdsaSignature
{
    /// <summary>DER → r ‖ s, each left-padded to <paramref name="fieldBytes"/>. Throws CryptographicException for anything
    /// that isn't exactly one SEQUENCE of two non-negative INTEGERs that fit.</summary>
    public static byte[] DerToP1363(ReadOnlySpan<byte> der, int fieldBytes = 32)
    {
        try
        {
            var reader = new AsnReader(der.ToArray(), AsnEncodingRules.DER);
            var seq = reader.ReadSequence();
            reader.ThrowIfNotEmpty();
            var r = seq.ReadIntegerBytes().Span;
            var s = seq.ReadIntegerBytes().Span;
            seq.ThrowIfNotEmpty();
            var result = new byte[fieldBytes * 2];
            Put(r, result.AsSpan(0, fieldBytes));
            Put(s, result.AsSpan(fieldBytes, fieldBytes));
            return result;
        }
        catch (AsnContentException e)
        {
            throw new CryptographicException("Malformed ECDSA signature.", e);
        }
    }

    private static void Put(ReadOnlySpan<byte> integer, Span<byte> dest)
    {
        if (integer.Length > 0 && (integer[0] & 0x80) != 0) throw new CryptographicException("Negative ECDSA integer.");
        if (integer.Length > 1 && integer[0] == 0) integer = integer[1..];
        if (integer.Length > dest.Length) throw new CryptographicException("ECDSA integer too long.");
        integer.CopyTo(dest[(dest.Length - integer.Length)..]);
    }
}
