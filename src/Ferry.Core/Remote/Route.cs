using System.Net.Sockets;

namespace Ferry.Core.Remote;

/// <summary>None of a paired device's addresses is that device. Never offers to trust whoever answered instead.</summary>
public sealed class NotThatDeviceException(FingerprintMismatchException seen)
    : IOException($"Your device did not answer, and another one is using its address {seen.Host}. Nothing was sent to it. If Ferry was reinstalled there, pair the two again.", seen);

/// <summary>Finds the way to a paired device among its addresses: home first, Tailscale after a short head start. An
/// address that turns out to belong to someone else (another certificate) or breaks off is passed over.</summary>
public static class Route
{
    public static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(15);
    /// <summary>For one address while others are left: some VPNs and routers accept any connection and then say nothing.</summary>
    public static readonly TimeSpan TryLimit = TimeSpan.FromSeconds(5);

    private sealed record Open(string Host) : IDisposable { public void Dispose() { } }

    /// <param name="connect">Connects to one address and checks its certificate before it sends anything private. A
    /// refusal by the right device (wrong login, busy) must not look like a network failure: it ends the search.</param>
    /// <param name="hostSpeaksFirst">FTP: an address counts as open once it has said something.</param>
    public static async Task<T> ConnectAsync<T>(IReadOnlyList<string> hosts, int port, bool hostSpeaksFirst,
        Func<string, CancellationToken, Task<T>> connect, CancellationToken ct)
    {
        var left = hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        FingerprintMismatchException? stranger = null;
        Exception? last = null;
        while (left.Count > 0)
        {
            string host;
            try { host = await FirstOpenAsync(left, port, hostSpeaksFirst, ct); }
            catch (AggregateException e)
            {
                last ??= e.InnerExceptions.OfType<SocketException>().FirstOrDefault(s => s.SocketErrorCode == SocketError.ConnectionRefused) ?? e.InnerException;
                break;
            }
            catch (TimeoutException e) { last ??= e; break; }
            left.Remove(host);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (left.Count > 0) limit.CancelAfter(TryLimit);
            try { return await connect(host, limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { last = new TimeoutException($"No answer from {host}:{port}."); }
            catch (FingerprintMismatchException e) { stranger ??= e; }
            catch (Exception e) when (e is SocketException or IOException or TimeoutException) { last = e; }
        }
        if (stranger != null) throw new NotThatDeviceException(stranger);
        if (last != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(last);
        throw new IOException("This device has no address.");
    }

    /// <summary>The first address where something listens on <paramref name="port"/>.</summary>
    private static async Task<string> FirstOpenAsync(IReadOnlyList<string> hosts, int port, bool hostSpeaksFirst, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(OpenLimit);
        try
        {
            using var open = await Race.FirstAsync<Open>([.. hosts.Select(h => (Func<CancellationToken, Task<Open>>)(async t =>
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(h, port, t);
                if (hostSpeaksFirst && await tcp.GetStream().ReadAsync(new byte[1], t) == 0) throw new IOException($"{h}:{port} closed the connection.");
                return new Open(h);
            }))], limit.Token);
            return open.Host;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The device did not answer at any of its addresses.");
        }
    }
}
