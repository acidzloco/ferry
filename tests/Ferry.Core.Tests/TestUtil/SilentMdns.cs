using System.Net;
using Ferry.Core.Discovery;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>An mDNS transport that hears and says nothing: tests and screenshots never see the real network's devices.</summary>
public sealed class SilentMdns : IMdnsTransport
{
    public event Action<ReceivedPacket>? Received { add { } remove { } }
    public void Send(byte[] packet, IPEndPoint? to = null) { }
    public void Dispose() { }
}
