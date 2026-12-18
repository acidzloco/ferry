using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ferry.Core.Ai;

/// <summary>
/// The MCP side of Ferry's AI helpers (ModelContextProtocol.Core, pinned): one server per session over the pipe's
/// streams, exposing exactly nine file tools. No tool runs commands, sends input, reads screens or returns file
/// contents (AUDIT.md rule); everything goes through <see cref="AiHelpers"/>.
/// </summary>
public static class McpBinding
{
    public static string Version { get; } = typeof(McpBinding).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static McpServer Create(Stream input, Stream output, IEnumerable<McpServerTool> tools)
    {
        var collection = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in tools) collection.Add(tool);
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "ferry", Version = Version },
            ToolCollection = collection,
        };
        return McpServer.Create(new StreamServerTransport(input, output, "ferry"), options);
    }

    /// <param name="session">Cancelled when the session ends (disconnect, Forget, kill switch): every running call and
    /// open popup stops.</param>
    /// <param name="disconnect">Called after a "Deny and disconnect this AI" answer: the host ends the session.</param>
    public static McpServer Create(Stream input, Stream output, AiHelpers helpers, AiCaller caller,
        CancellationToken session = default, Action? disconnect = null)
    {
        async Task<CallToolResult> Run(CancellationToken ct, Func<CancellationToken, Task<object>> work)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, session);
            try
            {
                var result = await work(linked.Token);
                return new CallToolResult { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result, result.GetType(), Json) }] };
            }
            catch (AiRefusedException e)
            {
                if (e.Disconnect) disconnect?.Invoke();
                return Error(e.Message);
            }
            catch (IOException e) when (e.Message.StartsWith("failed: ", StringComparison.Ordinal))
            {
                return Error(e.Message); // Ferry's own texts only: never a server's or the OS's
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Error("failed: internal error");
            }
        }

        McpServerTool Read(string name, string description, Delegate d) =>
            McpServerTool.Create(d, new McpServerToolCreateOptions { Name = name, Description = description, ReadOnly = true, Destructive = false, OpenWorld = false });

        McpServerTool Write(string name, string description, bool destructive, Delegate d) =>
            McpServerTool.Create(d, new McpServerToolCreateOptions { Name = name, Description = description, ReadOnly = false, Destructive = destructive, OpenWorld = false });

        const string Location = "\"local:<AI folder name>\" or \"site:<AI site name>\" (from list_sites).";
        const string PathText = "Path inside that location, '/'-separated; '/' or empty is its top.";
        const string RequestId = "Optional id you choose; repeating it within 10 minutes returns the first answer instead of asking again.";

        McpServerTool[] tools =
        [
            Read("list_sites", "The places you may use: the owner's AI folders and AI sites, with kind and read-only flag.",
                (CancellationToken ct) => Run(ct, _ => Task.FromResult<object>(helpers.ListSites(caller)))),
            Read("list_dir", "Lists one folder (at most 1,000 entries; 'more' says if there are more).",
                ([Description(Location)] string location, [Description(PathText)] string path, CancellationToken ct) =>
                    Run(ct, async t => await helpers.ListDirAsync(caller, location, path, t))),
            Read("queue_status", "The AI helpers' transfers (all clients) and how many transfers the owner has.",
                (CancellationToken ct) => Run(ct, _ => Task.FromResult<object>(helpers.QueueStatus(caller)))),
            Read("server_status", "Whether Ferry's FTP server is running, its port and how many sessions it has.",
                (CancellationToken ct) => Run(ct, _ => Task.FromResult<object>(helpers.ServerStatus(caller)))),
            Write("queue_upload", "Asks the owner, then queues a local file or folder from an AI folder to an AI site, into the folder to_path.", false,
                ([Description("A \"local:<AI folder name>\" location.")] string from_location, [Description(PathText)] string from_path,
                 [Description("A \"site:<AI site name>\" location.")] string to_location, [Description("The folder it goes into.")] string to_path,
                 [Description(RequestId)] string? request_id = null, CancellationToken ct = default) =>
                    Run(ct, async t => await helpers.QueueUploadAsync(caller, from_location, from_path, to_location, to_path, request_id, t))),
            Write("queue_download", "Asks the owner, then queues a file or folder from an AI site into an AI folder that isn't read-only, into the folder to_path.", false,
                ([Description("A \"site:<AI site name>\" location.")] string from_location, [Description(PathText)] string from_path,
                 [Description("A \"local:<AI folder name>\" location.")] string to_location, [Description("The folder it goes into.")] string to_path,
                 [Description(RequestId)] string? request_id = null, CancellationToken ct = default) =>
                    Run(ct, async t => await helpers.QueueDownloadAsync(caller, from_location, from_path, to_location, to_path, request_id, t))),
            Write("mkdir", "Asks the owner, then makes a folder (and its parents).", false,
                ([Description(Location)] string location, [Description(PathText)] string path,
                 [Description(RequestId)] string? request_id = null, CancellationToken ct = default) =>
                    Run(ct, async t => await helpers.MkdirAsync(caller, location, path, request_id, t))),
            Write("rename", "Asks the owner, then renames or moves within one location; never replaces an existing target.", true,
                ([Description(Location)] string location, [Description(PathText)] string from_path, [Description("The new path, same location.")] string to_path,
                 [Description(RequestId)] string? request_id = null, CancellationToken ct = default) =>
                    Run(ct, async t => await helpers.RenameAsync(caller, location, from_path, to_path, request_id, t))),
            Write("delete", "Asks the owner, then deletes one file or one empty folder.", true,
                ([Description(Location)] string location, [Description(PathText)] string path,
                 [Description(RequestId)] string? request_id = null, CancellationToken ct = default) =>
                    Run(ct, async t => await helpers.DeleteAsync(caller, location, path, request_id, t))),
        ];
        return Create(input, output, tools);
    }

    private static CallToolResult Error(string text) => new() { IsError = true, Content = [new TextContentBlock { Text = text }] };
}
