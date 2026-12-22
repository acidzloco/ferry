using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Ferry.Core.Discovery;

/// <summary>DNS record types used by DNS-SD / mDNS (RFC 1035, RFC 6762, RFC 6763).</summary>
public enum DnsType : ushort
{
    A = 1,
    Ptr = 12,
    Txt = 16,
    Srv = 33,
    Any = 255,
}

/// <summary>A question in an mDNS message. <paramref name="UnicastReply"/> is the QU bit (RFC 6762 §5.4).</summary>
public sealed record DnsQuestion(string Name, DnsType Type, bool UnicastReply = false);

/// <summary>A resource record. Only the four types DNS-SD needs for <c>_ferry._tcp</c>.</summary>
public abstract record DnsRecord(string Name, DnsType Type, uint Ttl, bool CacheFlush);

public sealed record PtrRecord(string Name, string Target, uint Ttl = 120) : DnsRecord(Name, DnsType.Ptr, Ttl, false);

public sealed record ARecord(string Name, IPAddress Address, uint Ttl = 120) : DnsRecord(Name, DnsType.A, Ttl, true);

public sealed record SrvRecord(string Name, ushort Priority, ushort Weight, ushort Port, string Target, uint Ttl = 120)
    : DnsRecord(Name, DnsType.Srv, Ttl, true);

public sealed record TxtRecord(string Name, IReadOnlyList<string> Values, uint Ttl = 120)
    : DnsRecord(Name, DnsType.Txt, Ttl, true);

/// <summary>One mDNS packet (RFC 6762). Names are dot-joined without a trailing dot ("_ferry._tcp.local"); the root is "".</summary>
public sealed class MdnsMessage
{
    public ushort Id { get; set; }
    public bool IsResponse { get; set; }
    public bool Authoritative { get; set; }
    public List<DnsQuestion> Questions { get; } = [];
    /// <summary>Answer, authority and additional records, in arrival order (the distinction is not kept).</summary>
    public List<DnsRecord> Records { get; } = [];

    private const int MaxNameLength = 255;
    private const int MaxPointerJumps = 16;

    public byte[] ToBytes()
    {
        var buf = new List<byte>(512);
        var flags = (IsResponse ? 0x8000 : 0) | (Authoritative ? 0x0400 : 0);
        buf.Add((byte)(Id >> 8));
        buf.Add((byte)Id);
        buf.Add((byte)(flags >> 8));
        buf.Add((byte)flags);
        WriteU16(buf, (ushort)Questions.Count);
        WriteU16(buf, (ushort)Records.Count);
        WriteU16(buf, 0);
        WriteU16(buf, 0);
        foreach (var q in Questions)
        {
            WriteName(buf, q.Name);
            WriteU16(buf, (ushort)q.Type);
            WriteU16(buf, (ushort)(q.UnicastReply ? 0x8001 : 1));
        }
        foreach (var r in Records)
        {
            WriteName(buf, r.Name);
            WriteU16(buf, (ushort)r.Type);
            WriteU16(buf, (ushort)((r.CacheFlush ? 0x8000 : 0) | 1));
            WriteU32(buf, r.Ttl);
            var rdStart = buf.Count;
            WriteU16(buf, 0); // rdlength placeholder
            switch (r)
            {
                case PtrRecord ptr: WriteName(buf, ptr.Target); break;
                case ARecord a:
                    foreach (var b in a.Address.MapToIPv4().GetAddressBytes()) buf.Add(b);
                    break;
                case SrvRecord srv:
                    WriteU16(buf, srv.Priority);
                    WriteU16(buf, srv.Weight);
                    WriteU16(buf, srv.Port);
                    WriteName(buf, srv.Target);
                    break;
                case TxtRecord txt:
                    foreach (var v in txt.Values)
                    {
                        var bytes = Encoding.UTF8.GetBytes(v);
                        if (bytes.Length > 255) throw new FormatException("A TXT string is at most 255 bytes.");
                        buf.Add((byte)bytes.Length);
                        buf.AddRange(bytes);
                    }
                    break;
            }
            var rdLength = buf.Count - rdStart - 2;
            buf[rdStart] = (byte)(rdLength >> 8);
            buf[rdStart + 1] = (byte)rdLength;
        }
        return [.. buf];
    }

    /// <summary>Parses a packet; a malformed or truncated one is rejected, never partially kept.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out MdnsMessage message)
    {
        try
        {
            message = Parse(data);
            return true;
        }
        catch (FormatException)
        {
            message = new MdnsMessage();
            return false;
        }
    }

    private static MdnsMessage Parse(ReadOnlySpan<byte> data)
    {
        var pos = 0;
        if (data.Length < 12) throw new FormatException("Short mDNS header.");
        var m = new MdnsMessage
        {
            Id = ReadU16(data, ref pos),
        };
        var flags = ReadU16(data, ref pos);
        m.IsResponse = (flags & 0x8000) != 0;
        m.Authoritative = (flags & 0x0400) != 0;
        int qd = ReadU16(data, ref pos), an = ReadU16(data, ref pos), ns = ReadU16(data, ref pos), ar = ReadU16(data, ref pos);
        if ((flags & 0x7800) != 0) throw new FormatException("Not a standard query.");
        for (var i = 0; i < qd; i++)
        {
            var name = ReadName(data, ref pos);
            var type = (DnsType)ReadU16(data, ref pos);
            var cls = ReadU16(data, ref pos);
            m.Questions.Add(new DnsQuestion(name, type, (cls & 0x8000) != 0));
        }
        for (var i = 0; i < an + ns + ar; i++) m.Records.Add(ReadRecord(data, ref pos));
        return m;
    }

    private static DnsRecord ReadRecord(ReadOnlySpan<byte> data, ref int pos)
    {
        var name = ReadName(data, ref pos);
        var type = (DnsType)ReadU16(data, ref pos);
        var cls = ReadU16(data, ref pos);
        var ttl = ReadU32(data, ref pos);
        var rdLength = ReadU16(data, ref pos);
        var rdEnd = pos + rdLength;
        if (rdEnd > data.Length) throw new FormatException("Record runs past the packet.");
        var flush = (cls & 0x8000) != 0;
        DnsRecord record;
        switch (type)
        {
            case DnsType.Ptr:
                record = new PtrRecord(name, ReadName(data, ref pos), ttl);
                break;
            case DnsType.A:
                if (rdLength != 4) throw new FormatException("A record is 4 bytes.");
                record = new ARecord(name, new IPAddress(data.Slice(pos, 4)), ttl);
                pos = rdEnd;
                break;
            case DnsType.Srv:
            {
                var priority = ReadU16(data, ref pos);
                var weight = ReadU16(data, ref pos);
                var port = ReadU16(data, ref pos);
                var target = ReadName(data, ref pos);
                record = new SrvRecord(name, priority, weight, port, target, ttl);
                break;
            }
            case DnsType.Txt:
            {
                var values = new List<string>();
                while (pos < rdEnd)
                {
                    var len = data[pos++];
                    if (pos + len > rdEnd) throw new FormatException("TXT string runs past the record.");
                    values.Add(Encoding.UTF8.GetString(data.Slice(pos, len)));
                    pos += len;
                }
                record = new TxtRecord(name, values, ttl);
                break;
            }
            default:
                throw new FormatException($"Unsupported record type {(ushort)type}.");
        }
        // PTR names may be followed by padding inside rdata in theory; always land on rdEnd.
        if (pos > rdEnd) throw new FormatException("Record longer than its rdlength.");
        pos = rdEnd;
        return record;
    }

    private static void WriteName(List<byte> buf, string name)
    {
        if (name.Length == 0)
        {
            buf.Add(0);
            return;
        }
        var total = 1;
        foreach (var label in name.Split('.'))
        {
            if (label.Length is 0 or > 63) throw new FormatException($"Bad DNS label in '{name}'.");
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length > 63) throw new FormatException($"DNS label over 63 bytes in '{name}'.");
            total += bytes.Length + 1;
            if (total > MaxNameLength) throw new FormatException($"DNS name over 255 bytes: '{name}'.");
            buf.Add((byte)bytes.Length);
            buf.AddRange(bytes);
        }
        buf.Add(0);
    }

    private static string ReadName(ReadOnlySpan<byte> data, ref int pos)
    {
        var labels = new List<string>();
        var at = pos;
        var end = -1;
        var jumps = 0;
        var total = 0;
        while (true)
        {
            if (at >= data.Length) throw new FormatException("Name runs past the packet.");
            var len = data[at];
            if (len == 0)
            {
                if (end < 0) end = at + 1;
                break;
            }
            if ((len & 0xC0) == 0xC0)
            {
                if (at + 1 >= data.Length) throw new FormatException("Truncated name pointer.");
                if (++jumps > MaxPointerJumps) throw new FormatException("Name pointer loop.");
                var target = ((len & 0x3F) << 8) | data[at + 1];
                if (target >= data.Length) throw new FormatException("Name pointer past the packet.");
                if (end < 0) end = at + 2;
                at = target;
                continue;
            }
            if ((len & 0xC0) != 0) throw new FormatException("Bad label length bits.");
            if (at + 1 + len > data.Length) throw new FormatException("Label runs past the packet.");
            total += len + 1;
            if (total > MaxNameLength) throw new FormatException("Name over 255 bytes.");
            labels.Add(Encoding.UTF8.GetString(data.Slice(at + 1, len)));
            at += 1 + len;
        }
        pos = end;
        return string.Join('.', labels);
    }

    private static void WriteU16(List<byte> buf, ushort v)
    {
        buf.Add((byte)(v >> 8));
        buf.Add((byte)v);
    }

    private static void WriteU32(List<byte> buf, uint v)
    {
        buf.Add((byte)(v >> 24));
        buf.Add((byte)(v >> 16));
        buf.Add((byte)(v >> 8));
        buf.Add((byte)v);
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, ref int pos)
    {
        if (pos + 2 > data.Length) throw new FormatException("Short read.");
        var v = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos, 2));
        pos += 2;
        return v;
    }

    private static uint ReadU32(ReadOnlySpan<byte> data, ref int pos)
    {
        if (pos + 4 > data.Length) throw new FormatException("Short read.");
        var v = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, 4));
        pos += 4;
        return v;
    }
}
