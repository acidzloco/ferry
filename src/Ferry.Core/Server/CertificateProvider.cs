using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Ferry.Core.Server;

/// <summary>Self-signed server certificate for FTPS, created once and kept in app data.</summary>
public static class CertificateProvider
{
    private static readonly Lock Gate = new(); // two callers at first start must not both write the file

    public static X509Certificate2 LoadOrCreate(string pfxPath)
    {
        lock (Gate) return LoadOrCreateLocked(pfxPath);
    }

    private static X509Certificate2 LoadOrCreateLocked(string pfxPath)
    {
        if (!File.Exists(pfxPath))
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=Ferry", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // server auth
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            var dir = Path.GetDirectoryName(Path.GetFullPath(pfxPath));
            if (dir != null) Directory.CreateDirectory(dir);
            File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pkcs12));
        }
        // Re-import from PFX so the private key is usable by SslStream on Windows. iOS refuses the Exportable flag.
        return X509CertificateLoader.LoadPkcs12FromFile(pfxPath, null, OperatingSystem.IsIOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.Exportable);
    }

    public static string Fingerprint(X509Certificate cert) => FormatFingerprint(SHA256.HashData(cert.GetRawCertData()));

    public static string FormatFingerprint(ReadOnlySpan<byte> hash) => Convert.ToHexString(hash).Chunk(2)
        .Select(c => new string(c)).Aggregate((a, b) => a + ":" + b);
}
