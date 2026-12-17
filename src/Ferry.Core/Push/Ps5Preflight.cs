using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Ferry.Core.Push;

/// <summary>Online: ftpsrv greeted. Offline: nothing there (refused / no connect). NotAnswering: connected but no
/// greeting — usually another device is using ftpsrv's one connection.</summary>
public enum PreflightResult { Online, Offline, NotAnswering }

/// <summary>
/// A quick "is the PS5 there?" check before Ferry spends a retry: TCP connect and the FTP 220 greeting within
/// <see cref="Timeout"/>. Run it while holding the site's lease (it is a connection too); it closes its socket before
/// returning.
/// </summary>
public static class Ps5Preflight
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static async Task<PreflightResult> CheckAsync(string host, int port, TimeProvider time, CancellationToken ct)
    {
        // One deadline for the whole check, on the given clock. Every step is awaited with it — nothing is left running
        // after we return (an abandoned connect used to fail later as an unobserved "SocketException 995").
        using var timeout = new CancellationTokenSource(Timeout, time);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var token = deadline.Token;
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            try { await socket.ConnectAsync(host, port, token); }
            catch (SocketException) { return PreflightResult.Offline; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return PreflightResult.Offline; }

            try
            {
                using var stream = new NetworkStream(socket, ownsSocket: false);
                if ((await ReadLineAsync(stream, token))?.StartsWith("220", StringComparison.Ordinal) != true)
                    return PreflightResult.NotAnswering;
                // Say goodbye and wait for the answer, so the PS5 has finished with this connection before the push opens
                // the next one (one connection at a time, really). A missing answer doesn't change the result.
                try
                {
                    await stream.WriteAsync("QUIT\r\n"u8.ToArray(), token);
                    await ReadLineAsync(stream, token);
                }
                catch (Exception e) when (e is IOException or SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { }
                return PreflightResult.Online;
            }
            catch (Exception e) when (e is IOException or SocketException
                || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                return PreflightResult.NotAnswering;
            }
        }
        finally
        {
            // Abortive close (RST): the connection is gone at once on both sides — no half-closed socket that ftpsrv
            // could still serve and wait on, and nothing in FIN_WAIT/TIME_WAIT here.
            try { if (socket.Connected) socket.LingerState = new LingerOption(true, 0); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
            socket.Dispose();
        }
    }

    /// <summary>Connections from this PC to the PS5's ftpsrv that are open or being made (another program, Ferry's
    /// Browse on another site entry, or a stuck connection) — for the log when the PS5 doesn't answer. 0 when the host is
    /// a name, not an address, or the table can't be read.</summary>
    public static int OtherConnections(string host, int port)
    {
        if (!IPAddress.TryParse(host, out var address)) return 0;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Count(c =>
                c.State is TcpState.Established or TcpState.SynSent && c.RemoteEndPoint.Port == port
                && (c.RemoteEndPoint.Address.IsIPv4MappedToIPv6 ? c.RemoteEndPoint.Address.MapToIPv4() : c.RemoteEndPoint.Address).Equals(address));
        }
        catch (NetworkInformationException) { return 0; }
    }

    private static async Task<string?> ReadLineAsync(NetworkStream s, CancellationToken ct)
    {
        var bytes = new List<byte>(64);
        var one = new byte[1];
        while (bytes.Count < 512)
        {
            if (await s.ReadAsync(one, ct) == 0) return null;
            if (one[0] == '\n') break;
            bytes.Add(one[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray()).TrimEnd('\r');
    }
}
