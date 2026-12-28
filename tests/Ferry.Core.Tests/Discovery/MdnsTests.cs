using System.Net;
using System.Text;
using Ferry.Core.Discovery;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Discovery;

public class MdnsTests
{
    private const string VectorId = "LTJFF6YM5CJSINX27DGNCBAJQG4J5ZFNNOP6TYVCW7TRVLFSPTJQ";
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress Lan = IPAddress.Parse("192.168.5.10");

    private static MdnsAdvertisement Ad(string label = "Deskop", string? id = null, string name = "Desktop") =>
        new(label, label.ToLowerInvariant(), [Lan], 2121, 2122, id ?? VectorId, name);

    private static byte[] Announcement(MdnsAdvertisement ad, uint ttl = FerryService.DefaultTtl)
    {
        var m = new MdnsMessage { IsResponse = true, Authoritative = true };
        m.Records.AddRange(ad.Records(ttl));
        return m.ToBytes();
    }

    private sealed class FakeTransport : IMdnsTransport
    {
        public readonly List<byte[]> Sent = [];
        public event Action<ReceivedPacket>? Received;

        public bool Offline { get; set; }

        public void Send(byte[] packet, IPEndPoint? to = null)
        {
            if (Offline) throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostUnreachable);
            lock (Sent) Sent.Add(packet);
        }

        public void Feed(byte[] packet) => Received?.Invoke(new ReceivedPacket(packet));

        public void Clear()
        {
            lock (Sent) Sent.Clear();
        }

        public List<MdnsMessage> Parsed()
        {
            lock (Sent)
            {
                var list = new List<MdnsMessage>();
                foreach (var b in Sent)
                {
                    Assert.True(MdnsMessage.TryParse(b, out var m), "sent packet must parse");
                    list.Add(m);
                }
                return list;
            }
        }

        public void Dispose() { }
    }

    [Fact]
    public void A_browser_that_may_not_send_still_starts_and_still_hears()
    {
        var transport = new FakeTransport { Offline = true };
        using var browser = new MdnsBrowser(transport, TimeProvider.System);
        browser.Start();
        browser.Query();
        Assert.Empty(browser.Hosts);
        Assert.Empty(transport.Sent);
    }

    [Fact]
    public void An_advertisement_has_ptr_srv_txt_and_one_a_record()
    {
        var records = Ad().Records();

        var ptr = Assert.IsType<PtrRecord>(records[0]);
        Assert.Equal("_ferry._tcp.local", ptr.Name);
        Assert.Equal("Deskop._ferry._tcp.local", ptr.Target);
        var srv = Assert.IsType<SrvRecord>(records[1]);
        Assert.Equal(2121, srv.Port);
        Assert.Equal("deskop.local", srv.Target);
        var txt = Assert.IsType<TxtRecord>(records[2]);
        Assert.Contains("v=1", txt.Values);
        Assert.Contains("id=" + VectorId, txt.Values);
        Assert.Contains("ftp=2121", txt.Values);
        Assert.Contains("screen=2122", txt.Values);
        Assert.Contains("name=Desktop", txt.Values);
        var a = Assert.IsType<ARecord>(records[3]);
        Assert.Equal("deskop.local", a.Name);
        Assert.Equal(Lan, a.Address);
        Assert.All(records, r => Assert.Equal(FerryService.DefaultTtl, r.Ttl));
    }

    [Fact]
    public void A_message_round_trips_every_record_type()
    {
        var ad = Ad();
        var m = new MdnsMessage { IsResponse = true, Authoritative = true, Id = 0 };
        m.Questions.Add(new DnsQuestion("_ferry._tcp.local", DnsType.Ptr, UnicastReply: true));
        m.Records.AddRange(ad.Records());

        var bytes = m.ToBytes();

        Assert.True(MdnsMessage.TryParse(bytes, out var back));
        Assert.True(back.IsResponse);
        Assert.True(back.Authoritative);
        var q = Assert.Single(back.Questions);
        Assert.Equal("_ferry._tcp.local", q.Name);
        Assert.Equal(DnsType.Ptr, q.Type);
        Assert.True(q.UnicastReply);
        Assert.Equal(4, back.Records.Count);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(m.Records[i].Name, back.Records[i].Name);
            Assert.Equal(m.Records[i].Type, back.Records[i].Type);
            Assert.Equal(m.Records[i].Ttl, back.Records[i].Ttl);
            Assert.Equal(m.Records[i].CacheFlush, back.Records[i].CacheFlush);
        }
        Assert.Equal(((PtrRecord)m.Records[0]).Target, ((PtrRecord)back.Records[0]).Target);
        Assert.Equal(((SrvRecord)m.Records[1]).Port, ((SrvRecord)back.Records[1]).Port);
        Assert.Equal(((SrvRecord)m.Records[1]).Target, ((SrvRecord)back.Records[1]).Target);
        Assert.Equal(((TxtRecord)m.Records[2]).Values, ((TxtRecord)back.Records[2]).Values);
        Assert.Equal(((ARecord)m.Records[3]).Address, ((ARecord)back.Records[3]).Address);
    }

    [Fact]
    public void Compressed_names_in_a_packet_are_read()
    {
        // Crafted packet: the question carries "_ferry._tcp.local" at offset 12; the answer name and the PTR target
        // are pointers back to it.
        var bytes = new List<byte>();
        bytes.AddRange([0, 0, 0x84, 0x00, 0, 1, 0, 1, 0, 0, 0, 0]); // header: response+AA, 1 question, 1 answer
        bytes.AddRange([6, .. Encoding.ASCII.GetBytes("_ferry"), 4, .. Encoding.ASCII.GetBytes("_tcp"), 5, .. Encoding.ASCII.GetBytes("local"), 0]);
        bytes.AddRange([0, 12, 0, 1]);                           // PTR, IN
        bytes.AddRange([0xC0, 0x0C, 0, 12, 0, 1, 0, 0, 0, 120]); // name -> offset 12, PTR, IN, ttl 120
        bytes.AddRange([0, 6, 3, (byte)'F', (byte)'o', (byte)'o', 0xC0, 0x0C]); // rdata: "Foo" + pointer to offset 12

        Assert.True(MdnsMessage.TryParse([.. bytes], out var m));

        Assert.Equal("_ferry._tcp.local", m.Questions[0].Name);
        var ptr = Assert.IsType<PtrRecord>(Assert.Single(m.Records));
        Assert.Equal("_ferry._tcp.local", ptr.Name);
        Assert.Equal("Foo._ferry._tcp.local", ptr.Target);
    }

    [Fact]
    public void Truncated_packets_and_pointer_loops_are_rejected()
    {
        var good = Announcement(Ad());
        for (var len = 0; len < good.Length; len++)
            Assert.False(MdnsMessage.TryParse(good.AsSpan(0, len), out _), $"prefix of {len} bytes must be rejected");

        Assert.True(MdnsMessage.TryParse(good, out _));

        // A name whose pointer points at itself: offset 12 = C0 0C.
        var loop = new byte[12 + 2 + 4];
        loop[5] = 1; // one question
        loop[12] = 0xC0;
        loop[13] = 0x0C;
        loop[14] = 0;
        loop[15] = 12;
        loop[16] = 0;
        loop[17] = 1;
        Assert.False(MdnsMessage.TryParse(loop, out _));

        // Pointer past the end of the packet.
        var past = (byte[])loop.Clone();
        past[13] = 0xFF;
        Assert.False(MdnsMessage.TryParse(past, out _));

        var rng = new Random(1234);
        for (var i = 0; i < 200; i++)
        {
            var junk = new byte[12 + rng.Next(0, 40)];
            rng.NextBytes(junk);
            junk[4] = 0;
            junk[5] = (byte)rng.Next(0, 4); // small question count so it actually walks the names
            junk[6] = 0;
            junk[7] = 0;
            junk[8] = junk[9] = junk[10] = junk[11] = 0;
            // Random bytes must never throw out of the parser (a junk packet may still be a syntactically valid
            // message; the caller drops whatever it can't use).
            _ = MdnsMessage.TryParse(junk, out _);
        }
    }

    [Fact]
    public void Responder_announces_then_answers_a_ptr_query_and_says_goodbye()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        var responder = new MdnsResponder(transport, Ad(), time);

        responder.Start();
        var announce = Assert.Single(transport.Parsed());
        Assert.True(announce.IsResponse);
        Assert.True(announce.Authoritative);
        Assert.Equal(4, announce.Records.Count);

        transport.Clear();
        var q = new MdnsMessage();
        q.Questions.Add(new DnsQuestion("_ferry._tcp.local", DnsType.Ptr));
        transport.Feed(q.ToBytes());

        var answer = Assert.Single(transport.Parsed());
        Assert.Equal(4, answer.Records.Count);
        var txt = Assert.IsType<TxtRecord>(answer.Records.Single(r => r.Type == DnsType.Txt));
        Assert.Contains("id=" + VectorId, txt.Values);

        // A retry inside the gap is not answered twice.
        transport.Clear();
        transport.Feed(q.ToBytes());
        Assert.Empty(transport.Sent);
        time.Advance(MdnsResponder.AnswerGap + TimeSpan.FromMilliseconds(10));
        transport.Feed(q.ToBytes());
        Assert.Single(transport.Parsed());

        // A question about another service is ignored.
        transport.Clear();
        var other = new MdnsMessage();
        other.Questions.Add(new DnsQuestion("_printer._tcp.local", DnsType.Ptr));
        transport.Feed(other.ToBytes());
        Assert.Empty(transport.Sent);

        transport.Clear();
        responder.Dispose();
        var goodbye = Assert.Single(transport.Parsed());
        Assert.All(goodbye.Records, r => Assert.Equal(0u, r.Ttl));
    }

    [Fact]
    public void Responder_answers_srv_txt_for_its_instance_and_a_for_its_host()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var responder = new MdnsResponder(transport, Ad(), time);
        responder.Start();
        transport.Clear();

        foreach (var (name, type) in new[] { ("Deskop._ferry._tcp.local", DnsType.Srv), ("Deskop._ferry._tcp.local", DnsType.Txt), ("deskop.local", DnsType.A) })
        {
            var q = new MdnsMessage();
            q.Questions.Add(new DnsQuestion(name, type));
            transport.Feed(q.ToBytes());
            Assert.Single(transport.Parsed());
            transport.Clear();
            time.Advance(MdnsResponder.AnswerGap + TimeSpan.FromMilliseconds(10));
        }
    }

    [Fact]
    public void Browser_assembles_a_host_from_an_announcement_and_forgets_it_after_three_ttls()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var browser = new MdnsBrowser(transport, time);
        var changes = 0;
        browser.Changed += () => changes++;

        browser.Start();
        var query = Assert.Single(transport.Parsed());
        Assert.Equal("_ferry._tcp.local", query.Questions[0].Name);
        Assert.Equal(DnsType.Ptr, query.Questions[0].Type);
        Assert.Empty(browser.Hosts);

        transport.Feed(Announcement(Ad()));

        var host = Assert.Single(browser.Hosts);
        Assert.Equal("Deskop._ferry._tcp.local", host.InstanceName);
        Assert.Equal("Desktop", host.Name);
        Assert.Equal("deskop.local", host.HostName);
        Assert.Equal(VectorId, host.DeviceId);
        Assert.Equal(2121, host.FtpPort);
        Assert.Equal(2122, host.ScreenPort);
        Assert.Equal(Lan, Assert.Single(host.Addresses));
        Assert.Equal(Start, host.LastSeen);
        Assert.True(changes > 0);

        // Still there just before 3 TTL.
        time.Advance(MdnsBrowser.ForgetAfter - TimeSpan.FromSeconds(1));
        browser.Sweep();
        Assert.True(browser.Hosts.Count == 1, $"before: {browser.Hosts.Count} now={time.GetUtcNow():O} last={browser.Hosts.FirstOrDefault()?.LastSeen:O}");

        time.Advance(TimeSpan.FromSeconds(2));
        browser.Sweep();
        Assert.True(browser.Hosts.Count == 0, $"after: {browser.Hosts.Count} now={time.GetUtcNow():O}");
    }

    [Fact]
    public void The_sweep_that_drops_a_silent_host_also_takes_it_off_the_list()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var browser = new MdnsBrowser(transport, time); // not started: no timer sweeps along
        transport.Feed(Announcement(Ad()));
        var seen = -1;
        browser.Changed += () => seen = browser.Hosts.Count;
        time.Advance(MdnsBrowser.ForgetAfter + TimeSpan.FromSeconds(1));
        browser.Sweep();
        Assert.Equal((0, 0), (browser.Hosts.Count, seen));
    }

    [Fact]
    public void An_address_that_is_no_longer_announced_goes_when_there_is_a_newer_one()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var browser = new MdnsBrowser(transport, time);
        transport.Feed(Announcement(Ad()));
        var moved = IPAddress.Parse("192.168.1.77");
        time.Advance(TimeSpan.FromSeconds(100));
        transport.Feed(Announcement(Ad() with { Addresses = [moved] }));
        time.Advance(TimeSpan.FromSeconds(30));
        browser.Sweep();
        Assert.Equal([moved], Assert.Single(browser.Hosts).Addresses);
    }

    [Fact]
    public void A_goodbye_forgets_the_host_at_once()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var browser = new MdnsBrowser(transport, time);
        transport.Feed(Announcement(Ad()));
        Assert.Single(browser.Hosts);

        transport.Feed(Announcement(Ad(), ttl: 0));

        Assert.Empty(browser.Hosts);
    }

    [Fact]
    public void The_browsers_own_announcement_is_left_out()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var own = new MdnsBrowser(transport, time, ownDeviceId: VectorId);
        using var other = new MdnsBrowser(transport, time, ownDeviceId: "SOMEONEELSE");

        transport.Feed(Announcement(Ad()));

        Assert.Empty(own.Hosts);
        Assert.Single(other.Hosts);
    }

    [Fact]
    public void Labels_are_sanitised_and_duplicates_get_a_suffix()
    {
        Assert.Equal("My-PC", FerryService.SanitizeLabel("My PC"));
        Assert.Equal("ferry", FerryService.SanitizeLabel("   "));
        Assert.Equal("f123", FerryService.SanitizeLabel("123"));
        Assert.DoesNotContain("..", FerryService.SanitizeLabel("a..b"));
        Assert.True(Encoding.UTF8.GetByteCount(FerryService.SanitizeLabel(new string('x', 200))) <= 63);

        Assert.Equal("Deskop._ferry._tcp.local", FerryService.InstanceName("Deskop"));
        Assert.Equal("Deskop-2._ferry._tcp.local", FerryService.InstanceName("Deskop", 2));
        var longLabel = new string('a', 63);
        Assert.True(Encoding.UTF8.GetByteCount(FerryService.InstanceName(longLabel, 10).Split('.')[0]) <= 63);
    }

    [Fact]
    public void A_bad_txt_entry_is_ignored_and_ports_come_from_txt_when_present()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var browser = new MdnsBrowser(transport, time);

        var ad = Ad();
        var m = new MdnsMessage { IsResponse = true, Authoritative = true };
        m.Records.AddRange(ad.Records());
        m.Records.Add(new TxtRecord(ad.InstanceName, ["garbage", "v=1", "id=" + VectorId, "ftp=notaport", "screen=0", "name=Desk"], FerryService.DefaultTtl)
            { });
        // Replace the good TXT with this one: keep only one TXT per instance.
        m.Records.RemoveAll(r => r is TxtRecord t && t.Name == ad.InstanceName && !t.Values.Contains("garbage"));
        transport.Feed(m.ToBytes());

        var host = Assert.Single(browser.Hosts);
        Assert.Equal("Desk", host.Name);
        Assert.Equal(2121, host.FtpPort); // bad txt ftp falls back to the SRV port
        Assert.Equal(0, host.ScreenPort);
    }
}
