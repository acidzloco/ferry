using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.Screen.Auth;

/// <summary>Binds a key signature to one TLS host: what is signed is nonce ‖ the host's certificate fingerprint.</summary>
public static class ChannelBinding
{
    /// <summary>The canonical host fingerprint — the exact string FtpRemote pins in Site.PinnedFingerprint.</summary>
    public static string HostFingerprint(X509Certificate cert) => CertificateProvider.Fingerprint(cert);

    public static byte[] SignedData(ReadOnlySpan<byte> nonce, string hostFingerprint)
    {
        var fp = Encoding.UTF8.GetBytes(hostFingerprint);
        var data = new byte[nonce.Length + fp.Length];
        nonce.CopyTo(data);
        fp.CopyTo(data.AsSpan(nonce.Length));
        return data;
    }
}

/// <summary>This device's ECDSA P-256 key, kept in the secret store (DPAPI on Windows). Portable .NET only.</summary>
public sealed class DeviceIdentity : IDeviceSigner
{
    private const string SecretKey = "screen-device-key";
    private readonly ECDsa _key;

    private DeviceIdentity(ECDsa key)
    {
        _key = key;
        PublicKey = key.ExportSubjectPublicKeyInfo();
    }

    /// <summary>SubjectPublicKeyInfo (DER).</summary>
    public byte[] PublicKey { get; }

    /// <summary>This device's DeviceId (ADR 0001): BASE32(SHA-256(SPKI DER)).</summary>
    public string Id => DeviceId.Of(PublicKey);

    public static DeviceIdentity LoadOrCreate(ISecretStore store)
    {
        var saved = store.Get(SecretKey);
        if (saved != null)
        {
            try
            {
                var key = ECDsa.Create();
                key.ImportPkcs8PrivateKey(Convert.FromBase64String(saved), out _);
                if (key.KeySize == 256) return new DeviceIdentity(key);
            }
            catch (Exception e) when (e is CryptographicException or FormatException) { /* damaged: make a new one */ }
        }
        var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        store.Set(SecretKey, Convert.ToBase64String(fresh.ExportPkcs8PrivateKey()));
        return new DeviceIdentity(fresh);
    }

    public byte[] Sign(ReadOnlySpan<byte> nonce, string hostFingerprint) =>
        _key.SignData(ChannelBinding.SignedData(nonce, hostFingerprint), HashAlgorithmName.SHA256);

    /// <summary>False (never throws) for a malformed key, a key that isn't P-256, or a bad signature.</summary>
    public static bool Verify(byte[] spki, ReadOnlySpan<byte> nonce, string hostFingerprint, byte[] signature)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out _);
            return key.KeySize == 256 && key.VerifyData(ChannelBinding.SignedData(nonce, hostFingerprint), signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException) { return false; }
    }
}
