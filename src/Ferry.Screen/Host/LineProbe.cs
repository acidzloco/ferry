using System.Buffers.Binary;
using System.Net.Sockets;

namespace Ferry.Screen.Host;

/// <summary>The round trip Windows itself measures on a TCP connection: the line only, without the viewer's work.</summary>
internal static class LineProbe
{
    private const int SioTcpInfo = unchecked((int)0xD8000027);
    private const int RttOffset = 20; // TCP_INFO_v0.RttUs

    public static int? RoundTripMs(Socket? socket)
    {
        if (socket == null || !OperatingSystem.IsWindows()) return null;
        try
        {
            var info = new byte[256];
            if (socket.IOControl(SioTcpInfo, new byte[4], info) < RttOffset + 4) return null;
            return (int)Math.Min(60_000, BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(RttOffset)) / 1000);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { return null; }
    }
}
