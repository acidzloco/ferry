using System.Net.Sockets;
using System.Security.Authentication;

namespace Ferry.App.Services;

public static class RemoteErrors
{
    /// <summary>Failures from talking to a server that the UI shows as a message instead of crashing.</summary>
    public static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or SocketException
        or TimeoutException or AuthenticationException or InvalidOperationException
        or FluentFTP.Exceptions.FtpException or Renci.SshNet.Common.SshException;
}
