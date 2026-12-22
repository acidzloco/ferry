using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Ferry.Core.Discovery;

/// <summary>One datagram in or out of the mDNS group. The transport is a seam: the UDP one for real use, an in-memory one in tests.</summary>
public readonly record struct ReceivedPacket(byte[] Data, IPEndPoint? From = null);

public interface IMdnsTransport : IDisposable
{
    event Action<ReceivedPacket>? Received;
    void Send(byte[] packet, IPEndPoint? to = null);
}

/// <summary>Multicast UDP on 224.0.0.251:5353, joined on every up IPv4 interface (RFC 6762 §3, §5.5).</summary>
public sealed class UdpMdnsTransport : IMdnsTransport
{
    public static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);

    private readonly Socket _socket;
    private readonly CancellationTokenSource _stop = new();

    public event Action<ReceivedPacket>? Received;

    public UdpMdnsTransport()
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _socket.Bind(new IPEndPoint(IPAddress.Any, 5353));
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
        JoinInterfaces();
        _ = ReceiveLoopAsync();
    }

    private void JoinInterfaces()
    {
        var joined = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback) continue;
                foreach (var info in nic.GetIPProperties().UnicastAddresses)
                {
                    if (info.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(Group.Address, info.Address));
                    joined++;
                }
            }
            catch (SocketException) { /* one adapter refusing must not stop the others */ }
        }
        if (joined == 0)
        {
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group.Address, IPAddress.Any));
        }
    }

    public void Send(byte[] packet, IPEndPoint? to = null) => _socket.SendTo(packet, to ?? Group);

    private async Task ReceiveLoopAsync()
    {
        var buf = new byte[9000];
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var from = (EndPoint)new IPEndPoint(IPAddress.Any, 0);
                var res = await _socket.ReceiveFromAsync(buf, SocketFlags.None, from, ct).ConfigureAwait(false);
                if (res.ReceivedBytes <= 0) continue;
                Received?.Invoke(new ReceivedPacket(buf[..res.ReceivedBytes], res.RemoteEndPoint as IPEndPoint));
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { /* a cancelled/closed socket or a bad datagram: keep listening */ }
            catch (ObjectDisposedException) { break; }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _socket.Close(); } catch (SocketException) { }
        _stop.Dispose();
    }
}
