using System.Security.Cryptography;
using Android.Security.Keystore;
using Ferry.Core.Sites;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace Ferry.Android.Platform;

/// <summary>
/// Seals secrets.dat with an AES-256-GCM key that lives in the Android Keystore (alias ferry-secrets): created on first use,
/// never exportable, not bound to the screen lock. Sealed bytes = 12-byte IV + ciphertext + 16-byte tag.
/// </summary>
public sealed class KeystoreSealer : ISealer
{
    private const string Alias = "ferry-secrets";
    private const string Transform = "AES/GCM/NoPadding";
    private const int IvBytes = 12, TagBits = 128;
    private readonly Lock _gate = new();
    private IKey? _key;

    private IKey Key()
    {
        lock (_gate)
        {
            if (_key != null) return _key;
            var store = KeyStore.GetInstance("AndroidKeyStore")!;
            store.Load(null);
            if (store.GetKey(Alias, null) is { } existing) return _key = existing;
            var gen = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
            var spec = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
            spec.SetBlockModes(KeyProperties.BlockModeGcm);
            spec.SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone);
            spec.SetKeySize(256);
            spec.SetRandomizedEncryptionRequired(true);
            gen.Init(spec.Build());
            return _key = gen.GenerateKey()!;
        }
    }

    public byte[] Seal(byte[] plain)
    {
        try
        {
            var cipher = Cipher.GetInstance(Transform)!;
            cipher.Init(Javax.Crypto.CipherMode.EncryptMode, Key());
            var iv = cipher.GetIV()!;
            var body = cipher.DoFinal(plain)!;
            var result = new byte[iv.Length + body.Length];
            iv.CopyTo(result, 0);
            body.CopyTo(result, iv.Length);
            return result;
        }
        catch (Java.Lang.Exception e)
        {
            throw new CryptographicException("The phone's key store could not seal the secrets (" + e.GetType().Name + ").");
        }
    }

    public byte[] Open(byte[] sealedBytes)
    {
        if (sealedBytes.Length < IvBytes + TagBits / 8) throw new CryptographicException("Sealed secrets are too short.");
        try
        {
            var cipher = Cipher.GetInstance(Transform)!;
            cipher.Init(Javax.Crypto.CipherMode.DecryptMode, Key(), new GCMParameterSpec(TagBits, sealedBytes[..IvBytes]));
            return cipher.DoFinal(sealedBytes[IvBytes..])!;
        }
        catch (Java.Lang.Exception e)
        {
            // AEADBadTagException (tampered / another key), KeyPermanentlyInvalidatedException, provider errors.
            throw new CryptographicException("Sealed secrets could not be opened (" + e.GetType().Name + ").");
        }
    }
}
