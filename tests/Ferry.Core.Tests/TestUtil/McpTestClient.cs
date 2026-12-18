using System.IO.Pipelines;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>An MCP client wired to a server over in-memory pipes (no process, no OS pipe).</summary>
internal static class McpTestClient
{
    public static Task<McpTestSession> ConnectAsync(Func<Stream, Stream, McpServer> serve,
        string? protocolVersion = null, string clientName = "test", CancellationToken ct = default) =>
        ConnectToAsync(async (input, output) =>
        {
            var server = serve(input, output);
            try { await server.RunAsync(ct); }
            finally { await server.DisposeAsync(); }
        }, protocolVersion, clientName, ct);

    /// <summary>Like <see cref="ConnectAsync"/>, for a server that is a whole serve loop (e.g. AiHelpersHost.ServeAsync,
    /// which may ask the owner first or close at once). Returns when the handshake is done; throws if the server
    /// closed instead.</summary>
    public static Task<McpTestSession> ConnectToAsync(Func<Stream, Stream, Task> serve,
        string? protocolVersion = null, string clientName = "test", CancellationToken ct = default) =>
        Start(serve, out _).ConnectAsync(protocolVersion, clientName, ct);

    /// <summary>Starts the server side only; <see cref="McpTestPipe.ConnectAsync"/> then does the client handshake.</summary>
    public static McpTestPipe Start(Func<Stream, Stream, Task> serve, out Task serverRun)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        serverRun = Task.Run(async () =>
        {
            try { await serve(toServer.Reader.AsStream(), toClient.Writer.AsStream()); }
            finally { await toClient.Writer.CompleteAsync(); }
        });
        return new McpTestPipe(toServer, toClient, serverRun);
    }
}

/// <summary>A started server whose client side hasn't connected yet.</summary>
internal sealed class McpTestPipe(Pipe toServer, Pipe toClient, Task serverRun)
{
    public Task ServerRun { get; } = serverRun;

    /// <summary>The client goes away before (or instead of) the handshake.</summary>
    public Task CloseAsync() => toServer.Writer.CompleteAsync().AsTask();

    public async Task<McpTestSession> ConnectAsync(string? protocolVersion = null, string clientName = "test", CancellationToken ct = default)
    {
        var run = ServerRun;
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
