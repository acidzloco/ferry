using System.Net;

namespace Ferry.Core.Discovery;

/// <summary>
/// Answers mDNS queries for one ferry advertisement: PTR for the service type, SRV/TXT for the instance and A for the
/// host name. Announces at start and every half TTL; says goodbye (TTL 0) on dispose. RFC 6762 §6, §10.1.
/// </summary>
public sealed class MdnsResponder : IDisposable
{
    /// <summary>Repeated identical questions inside this window get one answer (a querier may retry within 1 s).</summary>
    public static readonly TimeSpan AnswerGap = TimeSpan.FromMilliseconds(250);

    private readonly IMdnsTransport _transport;
    private readonly MdnsAdvertisement _ad;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private long _lastAnswerMs = long.MinValue;
    private bool _started;
    private bool _disposed;

    public MdnsResponder(IMdnsTransport transport, MdnsAdvertisement advertisement, TimeProvider? time = null)
    {
        _transport = transport;
        _ad = advertisement;
        _time = time ?? TimeProvider.System;
        _transport.Received += OnReceived;
    }

    /// <summary>Announces the service and starts the half-TTL repeats.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }
        Send(FerryService.DefaultTtl);
        _ = RepeatAsync();
    }

    private async Task RepeatAsync()
    {
        var ct = _stop.Token;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(FerryService.DefaultTtl / 2), _time);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) Send(FerryService.DefaultTtl);
        }
        catch (OperationCanceledException) { }
    }

    internal void OnReceived(ReceivedPacket packet)
    {
        if (_disposed) return;
        if (!MdnsMessage.TryParse(packet.Data, out var message)) return;
        if (message.IsResponse) return;
        if (!AsksForUs(message)) return;
        var now = _time.GetTimestamp() * 1000 / _time.TimestampFrequency;
        lock (_gate)
        {
            if (_lastAnswerMs != long.MinValue && now - _lastAnswerMs < AnswerGap.TotalMilliseconds) return;
            _lastAnswerMs = now;
        }
        Send(FerryService.DefaultTtl);
    }

    private bool AsksForUs(MdnsMessage message)
    {
        foreach (var q in message.Questions)
        {
            var type = q.Type;
            if (type is not (DnsType.Ptr or DnsType.Srv or DnsType.Txt or DnsType.A or DnsType.Any)) continue;
            if (DnsEquals(q.Name, FerryService.Type) && type is DnsType.Ptr or DnsType.Any) return true;
            if (DnsEquals(q.Name, _ad.InstanceName) && type is DnsType.Srv or DnsType.Txt or DnsType.Any) return true;
            if (DnsEquals(q.Name, _ad.HostName) && type is DnsType.A or DnsType.Any) return true;
        }
        return false;
    }

    private void Send(uint ttl)
    {
        var message = new MdnsMessage { IsResponse = true, Authoritative = true };
        message.Records.AddRange(_ad.Records(ttl));
        _transport.Send(message.ToBytes());
    }

    internal static bool DnsEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Another announcement of the same service takes over: stop without a goodbye, so nobody sees it vanish.</summary>
    public void Retire() => Stop(goodbye: false);

    public void Dispose() => Stop(goodbye: true);

    private void Stop(bool goodbye)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _transport.Received -= OnReceived;
        try
        {
            if (goodbye && _started) Send(0); // goodbye: RFC 6762 §10.1
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
        _stop.Cancel();
        _stop.Dispose();
    }
}
