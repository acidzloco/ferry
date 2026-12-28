using System.Net;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>Port blocks for the FTP test servers.</summary>
internal static class FreePorts
{
    // Each test program starts somewhere else, so that two running at once seldom meet.
    private static int _nextPassive = Environment.ProcessId % 100 * 100;

    /// <summary>The next 100 ports that can really be used. Windows reserves whole blocks of 100 for itself (Hyper-V, WSL), on some
    /// machines also here; a server that got such a block answered "425 No passive port available".</summary>
    internal static int Block()
    {
        for (var tries = 0; tries < 100; tries++)
        {
            var first = 40000 + Interlocked.Add(ref _nextPassive, 100) % 10000; // wraps: above 50000 most is reserved
            if (Enumerable.Range(0, 10).All(i => CanBind(first + i * 11))) return first;
        }
        throw new InvalidOperationException("No free block of ports between 40000 and 50000.");
    }

    private static bool CanBind(int port)
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
        try { listener.Start(1); return true; }
        catch (System.Net.Sockets.SocketException) { return false; }
    }
}
