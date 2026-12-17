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
