using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ferry.Screen.Pairing;

/// <summary>
/// The hashes of a pairing. The joiner commits to its nonce before it sees the host's, so neither side (nor anyone
/// between them, who must use another certificate) can steer the number both people compare.
/// Every field is length-prefixed and every use has its own label.
/// </summary>
public static class PairingCrypto
{
    public const string JoinerRole = "ferry-pair-1 joiner";
    public const string HostRole = "ferry-pair-1 host";
    public const int NonceBytes = 32;

    public static byte[] Commit(byte[] joinerKey, byte[] joinerNonce) => Hash("ferry-pair-1 commit", joinerKey, joinerNonce);

    public static bool Opens(byte[]? commitment, byte[] joinerKey, byte[] joinerNonce) =>
        commitment != null && CryptographicOperations.FixedTimeEquals(commitment, Commit(joinerKey, joinerNonce));

    /// <summary>What each side signs with its device key (the signature also covers the host's certificate).</summary>
    public static byte[] Transcript(string role, byte[] hostKey, byte[] joinerKey, byte[] joinerNonce, byte[] hostNonce) =>
        Hash(role, hostKey, joinerKey, joinerNonce, hostNonce);

    /// <summary>The six digits both devices work out for themselves. Never sent.</summary>
    public static string Number(string hostFingerprint, byte[] hostKey, byte[] joinerKey, byte[] joinerNonce, byte[] hostNonce)
    {
        var hash = Hash("ferry-pair-1 number", Encoding.UTF8.GetBytes(hostFingerprint), hostKey, joinerKey, joinerNonce, hostNonce);
        return (BinaryPrimitives.ReadUInt64BigEndian(hash) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static byte[] Hash(string label, params byte[][] fields)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(Encoding.UTF8.GetBytes(label));
        foreach (var field in fields) Add(field);
        return hash.GetHashAndReset();

        void Add(byte[] data)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
            hash.AppendData(length);
            hash.AppendData(data);
        }
    }
}
