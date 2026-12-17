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
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timer = Task.Delay(Timeout, time, deadline.Token);
        using var client = new TcpClient();
        try
        {
            var connect = client.ConnectAsync(host, port, deadline.Token).AsTask();
            if (await Task.WhenAny(connect, timer) != connect) return PreflightResult.Offline;
            await connect; // throws when refused
        }
        catch (SocketException) { return PreflightResult.Offline; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return PreflightResult.Offline; }

        try
        {
            var stream = client.GetStream();
            var greeting = ReadLineAsync(stream, deadline.Token);
            if (await Task.WhenAny(greeting, timer) != greeting) return PreflightResult.NotAnswering;
            if ((await greeting)?.StartsWith("220", StringComparison.Ordinal) != true) return PreflightResult.NotAnswering;
            // Say goodbye and wait for the answer, so the PS5 has finished with this connection before the push opens
            // the next one (one connection at a time, really). A missing answer doesn't change the result.
            try
            {
                await stream.WriteAsync("QUIT\r\n"u8.ToArray(), deadline.Token);
                var bye = ReadLineAsync(stream, deadline.Token);
                await Task.WhenAny(bye, timer);
            }
            catch (Exception e) when (e is IOException or SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { }
            return PreflightResult.Online;
        }
        catch (Exception e) when (e is IOException or SocketException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return PreflightResult.NotAnswering;
        }
        finally
        {
            deadline.Cancel(); // stops the timer and any pending read; the socket closes with `client`
        }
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
