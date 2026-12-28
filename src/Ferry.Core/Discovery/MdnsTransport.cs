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
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        _ = ReceiveLoopAsync();
    }

    /// <summary>The adapters the group was joined on, by index. The system would send on one of them only, and on a PC
    /// with virtual or VPN adapters that is often not the home network: <see cref="Send"/> uses each.</summary>
    private volatile int[] _interfaces = [];
    private readonly Lock _sending = new();

    private void JoinInterfaces()
    {
        var joined = new List<int>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback) continue;
                var properties = nic.GetIPProperties();
                var any = false;
                foreach (var info in properties.UnicastAddresses)
                {
                    if (info.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    any = true;
                    try
                    {
                        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                            new MulticastOption(Group.Address, info.Address));
                    }
                    catch (SocketException) { /* joined before, or this adapter refuses: the others go on */ }
                }
                if (any) joined.Add(properties.GetIPv4Properties().Index);
            }
            catch (Exception e) when (e is SocketException or NetworkInformationException or PlatformNotSupportedException) { /* one adapter refusing must not stop the others */ }
        }
        _interfaces = [.. joined];
        if (joined.Count > 0) return;
        try { _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group.Address, IPAddress.Any)); }
        catch (SocketException) { /* no network yet: joined when one comes */ }
    }

    /// <summary>A cable, Wi-Fi or VPN came or went.</summary>
    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        try { if (!_stop.IsCancellationRequested) JoinInterfaces(); }
        catch (Exception x) when (x is ObjectDisposedException or NetworkInformationException) { /* closing, or the list was changing */ }
    }

    public void Send(byte[] packet, IPEndPoint? to = null)
    {
        var interfaces = _interfaces;
        if (to != null || interfaces.Length == 0) { _socket.SendTo(packet, to ?? Group); return; }
        var sent = false;
        SocketException? refused = null;
        lock (_sending)
            foreach (var index in interfaces)
            {
                try
                {
                    _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.HostToNetworkOrder(index));
                    _socket.SendTo(packet, Group);
                    sent = true;
                }
                catch (SocketException e) { refused = e; } // one adapter refusing must not stop the others
            }
        if (!sent && refused != null) throw refused;
    }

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
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _stop.Cancel();
        try { _socket.Close(); } catch (SocketException) { }
        _stop.Dispose();
    }
}
