using System.Security.Cryptography;
using Ferry.Screen.Auth;

namespace Ferry.Screen.Tests;

public class EcdsaSignatureTests
{
    [Fact]
    public void Der_from_a_keystore_style_signer_verifies_on_the_host()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var nonce = RandomNumberGenerator.GetBytes(32);
        const string fp = "AA:BB";
        var der = key.SignData(ChannelBinding.SignedData(nonce, fp), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var p1363 = EcdsaSignature.DerToP1363(der);
        Assert.Equal(64, p1363.Length);
        Assert.True(DeviceIdentity.Verify(key.ExportSubjectPublicKeyInfo(), nonce, fp, p1363));
    }

    private static byte[] Int(byte[] value) => [0x02, (byte)value.Length, .. value];
    private static byte[] Seq(params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).ToArray();
        return [0x30, (byte)body.Length, .. body];
    }
    private static byte[] Fill(int n, byte b) => Enumerable.Repeat(b, n).ToArray();

    public static TheoryData<byte[], byte[]> ShortAndSignedIntegers() => new()
    {
        // r = 31 bytes (left-padded to 32), s = 33 bytes with a 0x00 sign byte (stripped)
        { Seq(Int(Fill(31, 0x11)), Int([0x00, .. Fill(32, 0x99)])), [0x00, .. Fill(31, 0x11), .. Fill(32, 0x99)] },
        // both exactly 32 bytes, high bit clear
        { Seq(Int(Fill(32, 0x22)), Int(Fill(32, 0x33))), [.. Fill(32, 0x22), .. Fill(32, 0x33)] },
        // tiny r = 1
        { Seq(Int([0x01]), Int(Fill(32, 0x44))), [.. Fill(31, 0x00), 0x01, .. Fill(32, 0x44)] },
    };

    [Theory, MemberData(nameof(ShortAndSignedIntegers))]
    public void Short_and_sign_padded_integers_become_32_bytes_each(byte[] der, byte[] expected) =>
        Assert.Equal(expected, EcdsaSignature.DerToP1363(der));

    public static TheoryData<byte[]> Malformed() => new()
    {
        Array.Empty<byte>(),
        new byte[] { 0x31, 0x06, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01 },        // SET, not SEQUENCE
        new byte[] { 0x30, 0x09, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01 },        // length says more than there is
        Seq(Int([0x01]), Int([0x01])).Concat(new byte[] { 0x00 }).ToArray(),   // trailing byte
        Seq(Int([0x00, 0x00, .. Fill(32, 0x99)]), Int([0x01])),                // 34-byte r
        Seq(Int([0x01])),                                                       // only one integer
    };

    [Theory, MemberData(nameof(Malformed))]
    public void Malformed_der_is_refused(byte[] der) =>
        Assert.ThrowsAny<CryptographicException>(() => EcdsaSignature.DerToP1363(der));
}
