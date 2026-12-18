using System.Net.Sockets;
using System.Security.Authentication;

namespace Ferry.App.Services;

public static class RemoteErrors
{
    /// <summary>Shown instead of the server's reply when it insists on TLS session reuse for data connections (FileZilla
    /// Server's default), which .NET on Android can't do.</summary>
    public const string TlsReuseText = "This server requires TLS session reuse on data connections, which Ferry can't do from this device. Turn off \"require TLS session resumption\" on the server (FileZilla Server: Server → Configure → FTP over TLS), or use SFTP.";

    private static readonly string[] ReuseCodes = ["425", "450", "522", "534"];

    /// <summary>The text the UI shows for a failure: <see cref="TlsReuseText"/> for a session-reuse refusal anywhere in the
    /// exception chain, otherwise the exception's own message.</summary>
    public static string Describe(Exception e)
    {
        for (var x = e; x != null; x = x.InnerException)
            if (x is FluentFTP.Exceptions.FtpCommandException c && ReuseCodes.Contains(c.CompletionCode) && IsReuseText(c.Message))
                return TlsReuseText;
        return e.Message;
    }

    private static bool IsReuseText(string m) =>
        m.Contains("session", StringComparison.OrdinalIgnoreCase)
        && (m.Contains("resum", StringComparison.OrdinalIgnoreCase) || m.Contains("reuse", StringComparison.OrdinalIgnoreCase));

    /// <summary>Failures from talking to a server that the UI shows as a message instead of crashing.</summary>
    public static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or SocketException
        or TimeoutException or AuthenticationException or InvalidOperationException
        or FluentFTP.Exceptions.FtpException or Renci.SshNet.Common.SshException;
}
