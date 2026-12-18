namespace Ferry.Core.Sites;

/// <summary>Encrypts bytes with a platform key that never leaves the device (Android Keystore AES-GCM on the phone).</summary>
public interface ISealer
{
    byte[] Seal(byte[] plain);

    /// <summary>Throws System.Security.Cryptography.CryptographicException when the data is damaged or another key sealed it.</summary>
    byte[] Open(byte[] sealedBytes);
}
