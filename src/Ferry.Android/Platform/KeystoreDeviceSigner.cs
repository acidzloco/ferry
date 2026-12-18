using System.Security.Cryptography;
using Android.Runtime;
using Android.Security.Keystore;
using Ferry.Screen.Auth;
using Java.Security;
using Java.Security.Spec;

namespace Ferry.Android.Platform;

/// <summary>
/// The phone's remote-screen device key: P-256 in the Android Keystore (alias ferry-screen-device, StrongBox when the phone
/// has it). The private key never leaves the key store; hosts see the SPKI public key and P1363 signatures, exactly like
/// the PC's DeviceIdentity.
/// </summary>
public sealed class KeystoreDeviceSigner : IDeviceSigner
{
    private const string Alias = "ferry-screen-device";
    private readonly IPrivateKey _key;

    public KeystoreDeviceSigner()
    {
        try
        {
            var store = KeyStore.GetInstance("AndroidKeyStore")!;
            store.Load(null);
            if (!store.ContainsAlias(Alias))
            {
                try { Generate(strongBox: true); }
                catch (StrongBoxUnavailableException) { Generate(strongBox: false); }
            }
            _key = store.GetKey(Alias, null)!.JavaCast<IPrivateKey>()!;
            PublicKey = store.GetCertificate(Alias)!.PublicKey!.GetEncoded()!;
        }
        catch (Java.Lang.Exception e)
        {
            throw new CryptographicException("The phone's key store could not make the device key (" + e.GetType().Name + ").");
        }
    }

    private static void Generate(bool strongBox)
    {
        var gen = KeyPairGenerator.GetInstance(KeyProperties.KeyAlgorithmEc, "AndroidKeyStore")!;
        var spec = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Sign); // builder methods mutate and return it
        spec.SetAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"));
        spec.SetDigests(KeyProperties.DigestSha256);
        if (strongBox) spec.SetIsStrongBoxBacked(true);
        gen.Initialize(spec.Build());
        gen.GenerateKeyPair();
    }

    public byte[] PublicKey { get; }

    public byte[] Sign(ReadOnlySpan<byte> nonce, string hostFingerprint)
    {
        var data = ChannelBinding.SignedData(nonce, hostFingerprint);
        try
        {
            var signature = Signature.GetInstance("SHA256withECDSA")!;
            signature.InitSign(_key);
            signature.Update(data);
            return EcdsaSignature.DerToP1363(signature.Sign()!);
        }
        catch (Java.Lang.Exception e)
        {
            throw new CryptographicException("The phone's key store could not sign (" + e.GetType().Name + ").");
        }
    }
}
