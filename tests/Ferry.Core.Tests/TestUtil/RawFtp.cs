using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>Minimal raw control-channel client for protocol-level assertions.</summary>
public sealed class RawFtp : IDisposable
{
    private readonly TcpClient _tcp = new();
    private StreamReader _reader = null!;
    private Stream _stream = null!;

    public static async Task<(RawFtp Client, string Greeting)> ConnectAsync(int port)
    {
        var c = new RawFtp();
        await c._tcp.ConnectAsync("127.0.0.1", port);
        c._stream = c._tcp.GetStream();
        c._reader = new StreamReader(c._stream, new UTF8Encoding(false));
        return (c, await c.ReadReplyAsync());
    }

    /// <summary>Connects to the loopback server from another local address (e.g. 127.0.0.2: "another PC").</summary>
    public static async Task<RawFtp> ConnectFromAsync(IPAddress local, int port)
    {
        var c = new RawFtp();
        c._tcp.Client.Bind(new IPEndPoint(local, 0));
        await c._tcp.ConnectAsync("127.0.0.1", port);
        c._stream = c._tcp.GetStream();
        c._reader = new StreamReader(c._stream, new UTF8Encoding(false));
        await c.ReadReplyAsync();
        return c;
    }

    public async Task<string> SendAsync(string command)
    {
        var bytes = Encoding.UTF8.GetBytes(command + "\r\n");
        await _stream.WriteAsync(bytes);
        return await ReadReplyAsync();
    }

    /// <summary>Sends raw bytes followed by CRLF and reads the reply.</summary>
    public async Task<string> SendBytesAsync(byte[] line)
    {
        await _stream.WriteAsync(line);
        await _stream.WriteAsync("\r\n"u8.ToArray());
        return await ReadReplyAsync();
    }

    /// <summary>Writes bytes without a line end and without waiting for a reply.</summary>
    public async Task WriteRawAsync(byte[] bytes) => await _stream.WriteAsync(bytes);

    public async Task<string> LoginAsync(string user = TestServer.User, string pass = TestServer.Pass)
    {
        await SendAsync("USER " + user);
        return await SendAsync("PASS " + pass);
    }

    public Task<string> ReadAsync() => ReadReplyAsync();

    /// <summary>AUTH TLS, then the control channel runs over TLS (any certificate accepted: tests only).</summary>
    public async Task StartTlsAsync()
    {
        var reply = await SendAsync("AUTH TLS");
        if (!reply.StartsWith("234", StringComparison.Ordinal)) throw new IOException(reply);
        var ssl = new SslStream(_tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("127.0.0.1");
        _stream = ssl;
        _reader = new StreamReader(_stream, new UTF8Encoding(false));
    }

    /// <summary>PASV, returning the data endpoint it names.</summary>
    public async Task<IPEndPoint> PasvAsync()
    {
        var reply = await SendAsync("PASV");
        if (!reply.StartsWith("227", StringComparison.Ordinal)) throw new IOException(reply);
        var n = reply[(reply.IndexOf('(') + 1)..reply.IndexOf(')')].Split(',').Select(int.Parse).ToArray();
        return new IPEndPoint(new IPAddress([(byte)n[0], (byte)n[1], (byte)n[2], (byte)n[3]]), n[4] * 256 + n[5]);
    }

    private async Task<string> ReadReplyAsync()
    {
        var first = await _reader.ReadLineAsync() ?? throw new IOException("connection closed");
        if (first.Length < 4 || first[3] != '-') return first;
        var code = first[..3];
        var sb = new StringBuilder(first);
        while (true)
        {
            var line = await _reader.ReadLineAsync() ?? throw new IOException("connection closed");
            sb.Append('\n').Append(line);
            if (line.StartsWith(code + " ", StringComparison.Ordinal)) return sb.ToString();
        }
    }

    public void Dispose() => _tcp.Dispose();
}
