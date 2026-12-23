using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Ferry.Core.Server;

namespace Ferry.Screen.Pairing;

public enum InviteParse { Ok, NotFerry, NewerVersion, Damaged }

/// <summary>What the QR code carries: where the pairing port is, the certificate it must show, and a one-time token.
/// Never a password or a private key.</summary>
/// <param name="Fingerprint">The host's certificate in the canonical form (<see cref="CertificateProvider.Fingerprint"/>).</param>
/// <param name="Token">128 random bits, good for one pairing while the host's panel is open.</param>
public sealed record PairingInvite(string Name, IReadOnlyList<IPAddress> Addresses, int Port, string Fingerprint, byte[] Token)
{
    public const int Version = 1;
    public const int TokenBytes = 16;
    private const int MaxAddresses = 4;
    private const string Prefix = "ferry:pair?";

    public static byte[] NewToken() => RandomNumberGenerator.GetBytes(TokenBytes);

    public string ToText()
    {
        var addresses = Addresses.Select(NetworkClassifier.Normalize).Where(a => a.AddressFamily == AddressFamily.InterNetwork).Take(MaxAddresses);
        return string.Create(CultureInfo.InvariantCulture, $"{Prefix}v={Version}&n={Uri.EscapeDataString(Name)}&a={string.Join(',', addresses)}")
            + string.Create(CultureInfo.InvariantCulture, $"&p={Port}&f={Base64Url.EncodeToString(Convert.FromHexString(Fingerprint.Replace(":", "")))}&t={Base64Url.EncodeToString(Token)}");
    }

    public static InviteParse Parse(string? text, out PairingInvite? invite)
    {
        invite = null;
        if (text == null || !text.StartsWith(Prefix, StringComparison.Ordinal)) return InviteParse.NotFerry;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in text[Prefix.Length..].Split('&'))
            if (part.IndexOf('=') is > 0 and var i) fields[part[..i]] = part[(i + 1)..];
        if (!Number("v", out var version) || version < 1) return InviteParse.Damaged;
        if (version > Version) return InviteParse.NewerVersion;
        if (!Number("p", out var port) || port is < 1 or > 65535) return InviteParse.Damaged;
        if (Bytes("f", 32) is not { } fingerprint || Bytes("t", TokenBytes) is not { } token) return InviteParse.Damaged;
        var addresses = new List<IPAddress>();
        foreach (var a in fields.GetValueOrDefault("a", "").Split(','))
        {
            // Pairing happens at home or over Tailscale: a code that points anywhere else isn't one Ferry made.
            if (!IPAddress.TryParse(a, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork
                || IPAddress.IsLoopback(ip) || !NetworkClassifier.IsLan(ip)) return InviteParse.Damaged;
            if (addresses.Count < MaxAddresses) addresses.Add(ip);
        }
        invite = new PairingInvite(Uri.UnescapeDataString(fields.GetValueOrDefault("n", "")), addresses, port,
            CertificateProvider.FormatFingerprint(fingerprint), token);
        return InviteParse.Ok;

        bool Number(string key, out int value) =>
            int.TryParse(fields.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out value);

        byte[]? Bytes(string key, int length)
        {
            try { return Base64Url.DecodeFromChars(fields.GetValueOrDefault(key, "")) is { } b && b.Length == length ? b : null; }
            catch (FormatException) { return null; }
        }
    }

    /// <summary>For logs: never the token.</summary>
    public override string ToString() => $"PairingInvite {{ {Name}, port {Port} }}";
}
