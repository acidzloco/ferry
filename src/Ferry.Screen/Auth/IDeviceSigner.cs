namespace Ferry.Screen.Auth;

/// <summary>This device's screen-login key as the viewer uses it: <see cref="DeviceIdentity"/> on Windows, an Android
/// Keystore key on the phone (the private key never leaves the Keystore there).</summary>
public interface IDeviceSigner
{
    /// <summary>SubjectPublicKeyInfo (DER) — what the host stores for an allowed device.</summary>
    byte[] PublicKey { get; }

    /// <summary>Signs nonce ‖ host fingerprint (<see cref="ChannelBinding.SignedData"/>) with ECDSA P-256 / SHA-256; IEEE
    /// P1363 form (r ‖ s, 64 bytes), which is what the host verifies.</summary>
    byte[] Sign(ReadOnlySpan<byte> nonce, string hostFingerprint);
}
