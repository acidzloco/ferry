using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Ferry.Core.Remote;
using Ferry.Screen.Auth;

namespace Ferry.Screen.Viewer;

/// <summary>Whether a host's screen port answers, and as whom. Asks for nothing: it leaves after the certificate.</summary>
public static class ScreenProbe
{
    /// <summary>The address that answered. Throws like a connection would.</summary>
    /// <param name="paired">Another certificate means another device, not a changed one.</param>
    public static async Task<string> FindAsync(IReadOnlyList<string> hosts, int port, string? pin, bool paired, CancellationToken ct)
    {
        try { return await Route.ConnectAsync(hosts, port, false, (h, t) => TouchAsync(h, port, pin, t), ct); }
        catch (NotThatDeviceException e) when (!paired) { throw e.InnerException!; }
    }

    private static async Task<string> TouchAsync(string host, int port, string? pin, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port, ct);
        string? seen = null;
        await using var ssl = new SslStream(tcp.GetStream(), false);
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert != null) seen = ChannelBinding.HostFingerprint(cert);
                    return seen != null && (pin == null || string.Equals(seen, pin, StringComparison.OrdinalIgnoreCase));
                },
            }, ct);
        }
        catch (AuthenticationException) when (pin != null && seen != null) { throw new FingerprintMismatchException(host, pin, seen); }
        catch (AuthenticationException e) { throw new IOException($"{host}:{port} is not a Ferry screen.", e); }
        return host;
    }
}
