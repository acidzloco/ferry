namespace Ferry.Core.Remote;

/// <summary>Trust-on-first-use prompt for TLS certificates and SSH host keys.</summary>
public interface ICertificateTrust
{
    /// <param name="fingerprintSha256">Uppercase hex, colon separated.</param>
    /// <returns>true to trust and continue.</returns>
    Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256);
}

public sealed class FingerprintMismatchException(string host, string expected, string actual)
    : Exception($"The identity of {host} changed! Expected {expected} but got {actual}. Possible man-in-the-middle.")
{
    public string Host { get; } = host;
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}

/// <summary>The server cannot continue a partial upload (no APPE/REST): the transfer must restart from 0.</summary>
public sealed class ResumeNotSupportedException(string path)
    : IOException($"The server cannot resume {path}; restarting from the beginning.");
