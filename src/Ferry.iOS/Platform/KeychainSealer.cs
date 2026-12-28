using System.Security.Cryptography;
using Ferry.Core.Sites;
using Foundation;
using Security;

namespace Ferry.iOS.Platform;

/// <summary>Seals secrets.dat with an AES-256-GCM key kept in the Keychain, on this device only (never in a backup that
/// another device can open). Sealed bytes = 12-byte nonce + ciphertext + 16-byte tag.</summary>
public sealed class KeychainSealer : ISealer
{
    private const int NonceBytes = 12, TagBytes = 16;
    private readonly Lock _gate = new();
    private byte[]? _key;

    private static SecRecord Query() => new(SecKind.GenericPassword) { Service = "ferry", Account = "secrets-key" };

    private byte[] Key()
    {
        lock (_gate)
        {
            if (_key != null) return _key;
            using var found = SecKeyChain.QueryAsData(Query(), false, out var status);
            if (status == SecStatusCode.Success && found is { Length: 32 }) return _key = found.ToArray();
            // Only "there is none" may make a new key: any other answer (a locked phone) would throw the old secrets away.
            if (status != SecStatusCode.ItemNotFound) throw new CryptographicException("The Keychain could not be read (" + status + ").");
            var fresh = RandomNumberGenerator.GetBytes(32);
            var record = Query();
            record.ValueData = NSData.FromArray(fresh);
            record.Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly;
            var added = SecKeyChain.Add(record);
            if (added != SecStatusCode.Success) throw new CryptographicException("The Keychain could not keep Ferry's key (" + added + ").");
            return _key = fresh;
        }
    }

    public byte[] Seal(byte[] plain)
    {
        var result = new byte[NonceBytes + plain.Length + TagBytes];
        RandomNumberGenerator.Fill(result.AsSpan(0, NonceBytes));
        using var aes = new AesGcm(Key(), TagBytes);
        aes.Encrypt(result.AsSpan(0, NonceBytes), plain, result.AsSpan(NonceBytes, plain.Length), result.AsSpan(NonceBytes + plain.Length));
        return result;
    }

    public byte[] Open(byte[] sealedBytes)
    {
        if (sealedBytes.Length < NonceBytes + TagBytes) throw new CryptographicException("Sealed secrets are too short.");
        var plain = new byte[sealedBytes.Length - NonceBytes - TagBytes];
        using var aes = new AesGcm(Key(), TagBytes);
        aes.Decrypt(sealedBytes.AsSpan(0, NonceBytes), sealedBytes.AsSpan(NonceBytes, plain.Length), sealedBytes.AsSpan(NonceBytes + plain.Length), plain);
        return plain;
    }
}
