using System.IO.Pipelines;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>An MCP client wired to a server over in-memory pipes (no process, no OS pipe).</summary>
internal static class McpTestClient
{
    public static async Task<McpTestSession> ConnectAsync(Func<Stream, Stream, McpServer> serve,
        string? protocolVersion = null, string clientName = "test", CancellationToken ct = default)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        var server = serve(toServer.Reader.AsStream(), toClient.Writer.AsStream());
        var run = Task.Run(async () =>
        {
            try { await server.RunAsync(ct); }
            finally { await server.DisposeAsync(); await toClient.Writer.CompleteAsync(); }
        }, ct);
        var transport = new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream(), null);
        var options = new McpClientOptions { ClientInfo = new Implementation { Name = clientName, Version = "1.0" } };
        if (protocolVersion != null) options.ProtocolVersion = protocolVersion;
        var client = await McpClient.CreateAsync(transport, options, null, ct);
        return new McpTestSession(client, run, toServer.Writer);
    }
}

/// <summary>The client, the server's run task, and a close that ends the server's input like a pipe that closes.</summary>
internal sealed class McpTestSession(McpClient client, Task serverRun, PipeWriter toServer) : IAsyncDisposable
{
    public McpClient Client { get; } = client;
    public Task ServerRun { get; } = serverRun;

    /// <summary>The client goes away: its end of the pipe closes, so the server sees end of input.</summary>
    public async Task CloseClientAsync()
    {
        await Client.DisposeAsync();
        await toServer.CompleteAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await CloseClientAsync();
        await ServerRun.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
